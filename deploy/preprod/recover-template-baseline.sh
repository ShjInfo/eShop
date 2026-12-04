#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
[[ $(hostname) == eshop-preprod-wk19 ]]
[[ $(docker info --format '{{.Name}}') == eshop-preprod-wk19 ]]

umask 077
stamp=$(date -u '+%Y%m%d%H%M%S%N')
evidence="evidence/$stamp"
restore_db="wk19_recovery_$stamp"
mkdir -p "$evidence"
compose=(docker compose --env-file .env --env-file release.env)

verify='SELECT (SELECT count(*) FROM dbo.ListingLibraryCategory),
               (SELECT count(*) FROM dbo.ListingLibraryVersion),
               (SELECT count(*) FROM dbo.ListingLibraryImage);'
"${compose[@]}" exec -T postgres psql -X -At -v ON_ERROR_STOP=1 -U wk19 -d platformdb -c "$verify" > "$evidence/template-counts.before"
"${compose[@]}" exec -T postgres pg_dump -U wk19 -Fc platformdb > "$evidence/platform.dump"
"${compose[@]}" exec -T postgres createdb -U wk19 "$restore_db"
"${compose[@]}" exec -T postgres pg_restore --exit-on-error -U wk19 -d "$restore_db" < "$evidence/platform.dump"
"${compose[@]}" exec -T postgres psql -X -At -v ON_ERROR_STOP=1 -U wk19 -d "$restore_db" -c "$verify" > "$evidence/template-counts.restored"
diff -u "$evidence/template-counts.before" "$evidence/template-counts.restored"
sha256sum "$evidence/platform.dump" > "$evidence/sha256.txt"
printf '%s\n' "$restore_db" > "$evidence/recovery-database.txt"
printf 'Recovered template counts: '
cat "$evidence/template-counts.restored"
printf 'Evidence: %s\n' "$evidence"
