#!/usr/bin/env python3
"""Rehearse an approved scoped template return from the simulated formal catalogue."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import pwd
from runpy import run_path
import socket
import subprocess
import sys
import uuid

HERE = Path(__file__).resolve().parent
SYNC = run_path(str(HERE / "sync-release.py"))
run, sql = SYNC["run"], SYNC["sql"]
SOURCE = "wk20_formal_promotion"
TEMPLATES = ("G08", "S25")


def test_shop():
    result = sql("platformdb", """SELECT ShopInstanceKey FROM dbo.Shop
        WHERE Id = 1 AND Name = 'WK19 预发布测试店' AND NOT IsDisabled;""").decode().strip()
    if not result:
        raise ValueError("The designated WK19 test shop is missing")
    return str(uuid.UUID(result))


def change_source(code, version, action, actor, operator):
    transitions = [("Draft", "Review", "submit"), ("Review", "Published", "publish")] if action == "publish" else [
        ("Published", "Retired", "retire")
    ]
    statements = ["BEGIN; LOCK TABLE dbo.ListingLibraryVersion IN SHARE ROW EXCLUSIVE MODE;"]
    for previous, target, step in transitions:
        scope = ", ShopIds = ARRAY[1]" if step == "publish" else ""
        reason = f"WK20 simulated {step} for designated test shop by {operator}".encode().hex()
        statements.append(f"""DO $step$
          BEGIN
            WITH changed AS (
              UPDATE dbo.ListingLibraryVersion v SET Status = '{target}', Revision = Revision + 1 {scope}
              WHERE v.Code = '{code}' AND v.Version = {version} AND v.Status = '{previous}'
                AND EXISTS (SELECT FROM dbo.Wk20TemplateImport i WHERE i.Code = v.Code
                    AND i.TargetVersion = v.Version AND i.TemplateDigest = v.Digest)
              RETURNING v.*)
            INSERT INTO dbo.ListingLibraryAudit(Code, Version, Revision, Actor, Action, Reason, Digest)
              SELECT Code, Version, Revision, '{actor}', '{step}', convert_from(decode('{reason}', 'hex'), 'UTF8'), Digest FROM changed;
            IF NOT FOUND THEN RAISE EXCEPTION 'unexpected simulated approval state'; END IF;
          END $step$;""")
    statements.append("COMMIT;")
    sql(SOURCE, "\n".join(statements))


def source_package(code, version, shop_key):
    data = sql(SOURCE, f"""
        SELECT jsonb_build_object('definition', v.Definition, 'status', v.Status, 'revision', v.Revision,
            'digest', trim(v.Digest), 'shopIds', v.ShopIds, 'shopKey', '{shop_key}'::uuid,
            'images', coalesce((SELECT jsonb_agg(jsonb_build_object('id', i.ImageKey, 'name', i.Name,
              'mime', i.MimeType, 'digest', trim(i.Digest), 'content', encode(i.Content, 'base64')) ORDER BY a.Ordinal)
              FROM dbo.ListingLibraryVersionImage a JOIN dbo.ListingLibraryImage i USING (ImageKey)
              WHERE a.Code = v.Code AND a.Version = v.Version), '[]'))
        FROM dbo.ListingLibraryVersion v JOIN dbo.Wk20TemplateImport i ON i.Code = v.Code AND i.TargetVersion = v.Version
        WHERE v.Code = '{code}' AND v.Version = {version} AND v.Digest = i.TemplateDigest
          AND v.Status IN ('Published', 'Retired') AND v.ShopIds = ARRAY[1];""")
    if not data.strip():
        raise ValueError("No approved template with the designated simulated opening scope")
    return (json.dumps(json.loads(data), ensure_ascii=False, sort_keys=True, indent=2) + "\n").encode()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("publish", "export", "apply", "retire"))
    parser.add_argument("package", type=Path)
    parser.add_argument("--code", choices=TEMPLATES, default="G08")
    parser.add_argument("--version", type=int, default=22)
    parser.add_argument("--map-next", action="store_true")
    args = parser.parse_args()
    path = args.package.resolve()
    os.chdir(HERE)
    os.umask(0o077)
    operator = pwd.getpwuid(os.geteuid()).pw_name
    actor = uuid.uuid5(uuid.NAMESPACE_URL, f"https://wk20.invalid/simulated-operator/{operator}")
    if socket.gethostname() != "eshop-preprod-wk19" or run("docker", "info", "--format", "{{.Name}}").decode().strip() != "eshop-preprod-wk19":
        sys.exit("Only the dedicated preproduction guest can run this rehearsal")
    if not 1 <= args.version <= 2**31 - 1:
        raise ValueError("Invalid source template version")
    if args.action != "apply" and path.exists():
        raise ValueError("The package output path already exists")
    shop_key = test_shop()
    if args.action in ("publish", "retire"):
        change_source(args.code, args.version, args.action, actor, operator)
    approved = source_package(args.code, args.version, shop_key)
    if args.action != "apply":
        with path.open("xb") as handle:
            handle.write(approved)
        print(hashlib.sha256(approved).hexdigest())
        return
    if path.stat().st_size > 16 * 1024 * 1024 or path.read_bytes() != approved:
        raise ValueError("Package differs from the current approved simulated source")
    mode = "yes" if args.map_next else "no"
    settings = (f"SET wk20.return_package = '{approved.hex()}';\nSET wk20.return_actor = '{actor}';\n"
                f"SET wk20.return_map_next = '{mode}';\n")
    print(sql("platformdb", settings + (HERE / "return-scoped-template.sql").read_text(encoding="utf-8")).decode().strip())


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.stderr.decode(errors="replace").strip())
    except (ValueError, OSError) as error:
        sys.exit(str(error))
