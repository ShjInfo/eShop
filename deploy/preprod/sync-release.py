#!/usr/bin/env python3
"""Apply a checked rehearsal release to the dedicated preproduction guest."""

import argparse
import base64
import datetime
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import sys


# WK-20261208-13：与 compose.yml/start.sh 的应用服务一一对应；
# 原 shop/basket/ordering 固定 rc-android 旧镜像已统一随 RELEASE 构建，纳入 digest 核验。
APPS = ("platform", "identity", "gateway", "web", "mockpay", "catalog", "shop", "basket", "ordering")
COMPOSE = ["docker", "compose", "--env-file", ".env", "--env-file", "release.env"]
SAFE_RELEASE = re.compile(r"(?:rc-[a-f0-9]{8}|wk20-[a-z0-9-]{1,36})\Z")


def run(*command, data=None, output=None):
    return subprocess.run(command, input=data, stdout=output or subprocess.PIPE,
                          stderr=subprocess.PIPE, check=True).stdout


def sql(database, query, output=None):
    return run(*COMPOSE, "exec", "-T", "postgres", "psql", "-XqAt", "-v", "ON_ERROR_STOP=1",
               "-U", "wk19", "-d", database, data=query.encode(), output=output)


def capture():
    tables = {
        "wk19_shop_0000000001": ("dbo.shoplistingdraft", "dbo.shoplistinggallery", "dbo.shoplistinggalleryitem",
                                 "dbo.shoplistinggalleryasset", "dbo.shoplistingserviceagreement", "dbo.product", "dbo.shoporder"),
        "eshop_rental_wk19": ("rental_sandbox_order", "rental_sandbox_attachment"),
    }
    result = {}
    for database, names in tables.items():
        for name in names:
            value = sql(database, f"""SELECT count(*), encode(sha256(convert_to(coalesce(
                string_agg(row_text, E'\\n' ORDER BY row_text), ''), 'UTF8')), 'hex')
                FROM (SELECT to_jsonb(t)::text AS row_text FROM {name} AS t) q;""").decode().strip()
            result[f"{database}/{name}"] = value
    result["platform draft templates"] = sql("platformdb", """SELECT count(*), encode(sha256(convert_to(
        coalesce(jsonb_agg(row_data ORDER BY code, version), '[]')::text, 'UTF8')), 'hex')
        FROM (SELECT v.code, v.version, to_jsonb(v) || jsonb_build_object('images', coalesce((
            SELECT jsonb_agg(to_jsonb(i) ORDER BY a.ordinal) FROM dbo.ListingLibraryVersionImage a
            JOIN dbo.ListingLibraryImage i ON a.imagekey = i.imagekey WHERE a.code = v.code AND a.version = v.version
        ), '[]')) AS row_data FROM dbo.ListingLibraryVersion v WHERE status IN ('Draft','Review')) q;""").decode().strip()
    result["rental files"] = run(*COMPOSE, "exec", "-T", "web", "sh", "-c",
                                 "find /rental -type f -exec sha256sum {} + | sort").decode().splitlines()
    return result


def settings():
    return dict(line.split("=", 1) for line in Path("release.env").read_text().splitlines())


def switch(label, guest):
    run(*COMPOSE, "down")  # Named volumes survive the application switch.
    run("bash", "start.sh", label, guest)


def verify_images(label, images):
    for service, expected in images.items():
        ref = f"eshop-wk19-{service}:{label}"
        if run("docker", "image", "inspect", "--format", "{{.Id}}", ref).decode().strip() != expected:
            raise ValueError(f"Image digest mismatch for {service}")


def verify_running(label, guest, images):
    for service, expected in images.items():
        container = run(*COMPOSE, "ps", "-q", service).decode().strip()
        if run("docker", "inspect", "--format", "{{.Image}}", container).decode().strip() != expected:
            raise ValueError(f"Running image mismatch for {service}")
    if label.startswith("wk20-"):
        marker = run("curl", "-fsS", "--max-time", "6", "--cacert", "tls/server.crt",
                     f"https://{guest}/wk20-release.json")
        if json.loads(marker)["release"] != label:
            raise ValueError("Web release marker mismatch")


def write_json(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def apply(args):
    raw = args.package.read_bytes()
    digest = hashlib.sha256(raw).hexdigest()
    if len(raw) > 16 * 1024 * 1024 or digest != args.sha256:
        raise ValueError("Package size or checksum validation failed")
    package = json.loads(raw)
    target, previous, images = package["release"], package["previous"], package["images"]
    if not SAFE_RELEASE.fullmatch(target) or not SAFE_RELEASE.fullmatch(previous) or target == previous:
        raise ValueError("Invalid release or predecessor")
    if set(images) != set(APPS) or any(not re.fullmatch(r"sha256:[a-f0-9]{64}", value) for value in images.values()):
        raise ValueError("Expected exact image IDs for all application services")
    verify_images(target, images)
    current = settings()
    guest = current["PREPROD_IP"]
    if current["RELEASE"] not in (previous, target):
        raise ValueError("The package predecessor does not match the installed release")

    stamp = datetime.datetime.now(datetime.UTC).strftime("%Y%m%dT%H%M%S%fZ")
    proof = Path("evidence") / f"wk20-{target}-{stamp}"
    proof.mkdir(parents=True)
    print(f"Evidence: {proof}", flush=True)
    before = capture()
    write_json(proof / "protected-before.json", before)
    write_json(proof / "release.json", {"release": target, "previous": previous, "sha256": digest, "images": images})
    with (proof / "platform.dump").open("wb") as backup:
        run(*COMPOSE, "exec", "-T", "postgres", "pg_dump", "-U", "wk19", "-Fc", "platformdb", output=backup)

    installed = current["RELEASE"]
    previous_images = {app: run("docker", "image", "inspect", "--format", "{{.Id}}",
                                f"eshop-wk19-{app}:{previous}").decode().strip() for app in APPS}
    submitted = False
    try:
        if installed != target:
            switch(target, guest)
        verify_running(target, guest, images)
        if capture() != before:
            raise RuntimeError("Protected data changed during the application switch")
        encoded = base64.b64encode(raw).decode()
        fail = "yes" if args.inject_failure else "no"
        prefix = f"SET wk20.package = '{encoded}';\nSET wk20.digest = '{digest}';\nSET wk20.fail = '{fail}';\n"
        submitted = True
        sql("platformdb", prefix + Path("apply-release.sql").read_text())
    except Exception as error:
        details = error.stderr.decode(errors="replace") if isinstance(error, subprocess.CalledProcessError) else str(error)
        (proof / "failure.txt").write_text(details, encoding="utf-8")
        # A failed SQL transaction never advances the database; put the previous app back.
        applied = False
        if submitted:
            journal = sql("platformdb", "SELECT to_regclass('dbo.wk20appliedrelease') IS NOT NULL;").decode().strip()
            applied = journal == "t" and sql("platformdb", f"SELECT EXISTS (SELECT FROM dbo.Wk20AppliedRelease WHERE Release='{target}');").decode().strip() == "t"
        if not applied:
            switch(previous, guest)
            verify_running(previous, guest, previous_images)
            recovered = capture()
            write_json(proof / "protected-recovered.json", recovered)
            if recovered != before:
                raise RuntimeError("Protected records differ after recovery") from error
            print(f"Restored {previous}; protected data unchanged", flush=True)
        raise RuntimeError(f"Sync failed; see {proof / 'failure.txt'}") from error

    after = capture()
    write_json(proof / "protected-after.json", after)
    if after != before:
        raise RuntimeError("Protected records differ after sync")
    print(f"Verified {target}; protected data unchanged", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("package", type=Path)
    parser.add_argument("sha256")
    parser.add_argument("--inject-failure", action="store_true")
    args = parser.parse_args()
    args.package = args.package.resolve()
    os.umask(0o077)
    os.chdir(Path(__file__).resolve().parent)
    if socket.gethostname() != "eshop-preprod-wk19" or run("docker", "info", "--format", "{{.Name}}").decode().strip() != "eshop-preprod-wk19":
        sys.exit("Only the dedicated preproduction guest and engine can apply WK20 packages")
    try:
        with Path(".wk20.lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            apply(args)
    except (ValueError, RuntimeError, OSError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
