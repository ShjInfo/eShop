#!/usr/bin/env bash
set -euo pipefail
# 预发布恢复演练：导出全部数据库，恢复到一个临时 PostgreSQL 容器，核对核心计数后清理。
# 不触碰正在运行的预发布容器，只读取源库；临时容器使用独立卷和 --network none。
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
source ./.env
backup="/tmp/preprod-restore-drill-$(date +%Y%m%d-%H%M%S).sql"
check=eshop-wk19-restore-check
volume="${check}-data"

cleanup() {
    docker rm -f "$check" >/dev/null 2>&1 || true
    docker volume rm "$volume" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker exec eshop-wk19-preprod-postgres-1 pg_dumpall -U wk19 > "$backup"
test -s "$backup"
echo "backup=$backup bytes=$(stat -c%s "$backup")"

docker rm -f "$check" >/dev/null 2>&1 || true
docker volume rm "$volume" >/dev/null 2>&1 || true
docker volume create "$volume" >/dev/null
docker run -d --name "$check" --network none \
    -e POSTGRES_PASSWORD="$DB_PASSWORD" \
    -v "$volume":/var/lib/postgresql/data \
    pgvector/pgvector:pg17 >/dev/null

for _ in $(seq 1 30); do
    if docker exec "$check" pg_isready -U postgres >/dev/null 2>&1; then break; fi
    sleep 2
done
docker exec "$check" pg_isready -U postgres >/dev/null

docker exec -i "$check" psql -U postgres -v ON_ERROR_STOP=1 < "$backup" >/dev/null

echo "--- restored core counts ---"
docker exec "$check" psql -U postgres -d platformdb -Atc \
    "select 'shops='||count(*) from dbo.shop union all select 'persons='||count(*) from dbo.person union all select 'shop_applications='||count(*) from dbo.shopapplication"
docker exec "$check" psql -U postgres -d wk19_shop_0000000001 -Atc \
    "select 'products='||count(*) from dbo.product union all select 'orders='||count(*) from dbo.shoporder union all select 'payments='||count(*) from dbo.onlinestockpayment"
docker exec "$check" psql -U postgres -d identitydb -Atc \
    "select 'identity_users='||count(*) from \"AspNetUsers\""
echo "RESTORE_DRILL_OK"
