#!/usr/bin/env python3
"""Rehearse template review, approval and draft import on the local preproduction guest."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
from runpy import run_path
import socket
import subprocess
import sys

TARGET = "wk20_formal_promotion"
TEMPLATES = ("G08", "S25")
LIMIT = 16 * 1024 * 1024
HERE = Path(__file__).resolve().parent
SYNC = run_path(str(HERE / "sync-release.py"))
run, sql = SYNC["run"], SYNC["sql"]


def reviewed_source(code, version):
    if code not in TEMPLATES or type(version) is not int or not 1 <= version <= 2**31 - 1:
        raise ValueError("Invalid source template or review version")
    result = sql("platformdb", f"""
        SELECT jsonb_build_object('format', 1, 'source', jsonb_build_object(
            'code', v.Code, 'version', v.Version, 'revision', v.Revision, 'digest', trim(v.Digest),
            'auditId', a.Id, 'submittedBy', a.Actor, 'submittedAt', a.OccurredAt, 'reason', a.Reason),
            'definition', v.Definition, 'images', coalesce((
                SELECT jsonb_agg(jsonb_build_object('id', i.ImageKey, 'name', i.Name, 'mime', i.MimeType,
                    'digest', trim(i.Digest), 'content', replace(encode(i.Content, 'base64'), E'\\n', '')) ORDER BY m.Ordinal)
                FROM dbo.ListingLibraryVersionImage m JOIN dbo.ListingLibraryImage i USING (ImageKey)
                WHERE m.Code = v.Code AND m.Version = v.Version), '[]'))
        FROM dbo.ListingLibraryVersion v JOIN dbo.ListingLibraryAudit a
          ON a.Code = v.Code AND a.Version = v.Version AND a.Revision = v.Revision AND a.Digest = v.Digest
        WHERE v.Code = '{code}' AND v.Version = {version} AND v.Status = 'Review' AND a.Action = 'submit';
    """)
    if not result.strip():
        raise ValueError("Source must be the exact submitted template revision")
    return json.loads(result)


def encode(package):
    return (json.dumps(package, ensure_ascii=False, sort_keys=True, indent=2) + "\n").encode()


def read_package(path):
    if path.stat().st_size > LIMIT:
        raise ValueError("Package is too large")
    raw = path.read_bytes()
    package = json.loads(raw)
    if not isinstance(package, dict) or set(package) != {"format", "source", "definition", "images"} or package["format"] != 1:
        raise ValueError("Package contains fields outside the reviewed template format")
    source = package["source"]
    definition = package["definition"]
    images = package["images"]
    if not isinstance(source, dict) or set(source) != {"code", "version", "revision", "digest", "auditId", "submittedBy", "submittedAt", "reason"}:
        raise ValueError("Invalid source review reference")
    if not isinstance(definition, dict) or set(definition) != {"Code", "Version", "Name", "Group", "Mode", "Example", "Rule", "Fields", "Agreement", "ServiceFamily", "DraftOnly"}:
        raise ValueError("Invalid template definition format")
    if (source["code"] not in TEMPLATES or definition["Code"] != source["code"] or definition["Version"] != source["version"]
            or not re.fullmatch(r"[0-9A-F]{64}", source["digest"])):
        raise ValueError("Package is not a supported rehearsal template")
    if (source["code"] == "G08" and definition["Agreement"] is not None
            or source["code"] == "S25" and not isinstance(definition["Agreement"], dict)):
        raise ValueError("Package has incompatible agreement content")
    if not isinstance(images, list) or not 1 <= len(images) <= 20 or any(
        not isinstance(image, dict) or set(image) != {"id", "name", "mime", "digest", "content"} for image in images
    ):
        raise ValueError("Invalid template gallery format")
    if package != reviewed_source(source["code"], source["version"]) or raw != encode(package):
        raise ValueError("Package differs from the frozen reviewed source")
    return package, hashlib.sha256(raw).hexdigest()


def json_sql(value):
    return f"convert_from(decode('{encode(value).hex()}', 'hex'), 'UTF8')::jsonb"


def approve(package, digest, reason):
    reason = reason.strip()
    if not 1 <= len(reason) <= 500:
        raise ValueError("An approval reason of 1–500 characters is required")
    data = json_sql({"source": package["source"], "digest": digest, "reason": reason,
                     "reviewer": pwd.getpwuid(os.geteuid()).pw_name})
    result = sql(TARGET, f"""BEGIN;
        LOCK TABLE dbo.ListingLibraryVersion IN SHARE ROW EXCLUSIVE MODE;
        WITH input AS (SELECT {data} AS doc)
        INSERT INTO dbo.Wk20TemplateApproval(PackageDigest, Code, SourceVersion, SourceReviewRevision, SourceAuditId, ExpectedHead, Reviewer, Reason)
        SELECT doc->>'digest', doc->'source'->>'code', (doc->'source'->>'version')::integer,
            (doc->'source'->>'revision')::bigint, (doc->'source'->>'auditId')::bigint,
            coalesce((SELECT max(v.Version) FROM dbo.ListingLibraryVersion v WHERE v.Code = doc->'source'->>'code'), 0),
            doc->>'reviewer', doc->>'reason' FROM input
        ON CONFLICT (PackageDigest) DO NOTHING;
        SELECT to_jsonb(a) FROM dbo.Wk20TemplateApproval a WHERE PackageDigest = '{digest}';
        COMMIT;""")
    print(result.decode().strip())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    export = commands.add_parser("export")
    export.add_argument("version", type=int)
    export.add_argument("package", type=Path)
    export.add_argument("--code", choices=TEMPLATES, default="G08")
    approval = commands.add_parser("approve")
    approval.add_argument("package", type=Path)
    approval.add_argument("--reason", required=True)
    importer = commands.add_parser("import")
    importer.add_argument("package", type=Path)
    args = parser.parse_args()
    args.package = args.package.resolve()
    os.chdir(HERE)
    os.umask(0o077)
    if socket.gethostname() != "eshop-preprod-wk19" or run("docker", "info", "--format", "{{.Name}}").decode().strip() != "eshop-preprod-wk19":
        sys.exit("Only the dedicated preproduction guest can run the WK20 promotion rehearsal")
    if args.command == "export":
        data = encode(reviewed_source(args.code, args.version))
        if len(data) > LIMIT:
            raise ValueError("Package is too large")
        with args.package.open("xb") as out:
            out.write(data)
        print(hashlib.sha256(data).hexdigest())
        return
    package, digest = read_package(args.package)
    if args.command == "approve":
        approve(package, digest, args.reason)
        return
    prefix = f"SET wk20.promotion_package = '{encode(package).hex()}';\nSET wk20.promotion_digest = '{digest}';\n"
    print(sql(TARGET, prefix + (HERE / "import-reviewed-template.sql").read_text(encoding="utf-8")).decode().strip())


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.stderr.decode(errors="replace").strip())
    except (ValueError, TypeError, KeyError, OSError) as error:
        sys.exit(str(error))
