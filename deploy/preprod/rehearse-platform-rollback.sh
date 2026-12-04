#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
[[ $(hostname) == eshop-preprod-wk19 ]]
[[ $(docker info --format '{{.Name}}') == eshop-preprod-wk19 ]]

baseline=${1:?Provide the baseline platform image tag}
[[ $baseline =~ ^baseline-[a-f0-9]{8}$ ]]
docker image inspect "eshop-wk19-platform:$baseline" >/dev/null
compose=(docker compose --env-file .env --env-file release.env)

umask 077
evidence="evidence/rollback-$(date -u '+%Y%m%d%H%M%S%N')"
mkdir -p "$evidence"
override="$evidence/baseline.yml"
printf 'services:\n  platform:\n    image: eshop-wk19-platform:%s\n' "$baseline" > "$override"

read_platform() {
    local attempts=30
    while (( attempts-- )); do
        if "${compose[@]}" exec -T ingress wget -qO- http://platform:8080/health; then
            printf '\n'
            docker inspect --format '{{.Config.Image}} {{.Image}}' "$("${compose[@]}" ps -q platform)"
            return 0
        fi
        sleep 2
    done
    return 1
}

restore_candidate() {
    "${compose[@]}" up -d --no-deps --force-recreate platform
}

read_platform > "$evidence/candidate-before.txt"
trap restore_candidate EXIT
"${compose[@]}" -f compose.yml -f "$override" up -d --no-deps --force-recreate platform
read_platform > "$evidence/baseline.txt"
grep -Fq "eshop-wk19-platform:$baseline " "$evidence/baseline.txt"
restore_candidate
trap - EXIT
read_platform > "$evidence/candidate-restored.txt"
diff -u "$evidence/candidate-before.txt" "$evidence/candidate-restored.txt"
printf 'Evidence: %s\n' "$evidence"
