#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

if [[ $(hostname) != eshop-preprod-wk19 ]]; then
    echo 'WK19 can only run on the dedicated preproduction guest.' >&2
    exit 1
fi
if [[ $(docker info --format '{{.Name}}') != eshop-preprod-wk19 ]]; then
    echo 'Docker is connected to a different engine.' >&2
    exit 1
fi

release=${1:?Usage: bash start.sh RELEASE GUEST_IP}
guest_ip=${2:?Usage: bash start.sh RELEASE GUEST_IP}
if [[ ! $release =~ ^[a-z0-9][a-z0-9._-]{0,62}$ || ! $guest_ip =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo 'Invalid release label or guest IP.' >&2
    exit 1
fi
ip -o -4 addr show scope global | awk '{split($4, addr, "/"); print addr[1]}' | grep -Fxq "$guest_ip"
if [[ ! -s rental-sandbox.sql ]]; then
    echo 'Stage docs/database/rental-sandbox.sql next to start.sh before deployment.' >&2
    exit 1
fi

umask 077
if [[ ! -s .env ]]; then
    {
        printf 'DB_PASSWORD=%s\n' "$(openssl rand -hex 24)"
        printf 'BUS_PASSWORD=%s\n' "$(openssl rand -hex 24)"
        printf 'IDENTITY_SECRET=%s\n' "$(openssl rand -hex 32)"
        printf 'PAYMENT_SECRET=%s\n' "$(openssl rand -hex 32)"
        printf 'RENTAL_SHOP_KEY=%s\n' "$(cat /proc/sys/kernel/random/uuid)"
        printf 'MERCHANT_PERSON_ID=%s\n' "$(cat /proc/sys/kernel/random/uuid)"
        printf 'MERCHANT_SEED_PASSWORD=%s\n' "Aa1-$(openssl rand -hex 18)"
    } > .env
fi

mkdir -p tls rental-sample
if [[ ! -s tls/server.crt ]] || ! openssl x509 -in tls/server.crt -noout -ext subjectAltName 2>/dev/null | grep -Fq "IP Address:$guest_ip"; then
    openssl req -x509 -newkey rsa:3072 -nodes -days 45 \
        -subj '/CN=eShop WK19 preproduction' -addext "subjectAltName=IP:$guest_ip" \
        -keyout tls/server.key -out tls/server.crt
fi

export RELEASE=$release PREPROD_IP=$guest_ip
mkdir -p attachment-store
if [[ ! -s attachment-store/thumbprint ]]; then
    temporary=$(mktemp -d)
    trap 'rm -f -- "$temporary/cert.pem" "$temporary/key.pem"; rmdir -- "$temporary"' EXIT
    openssl req -x509 -newkey rsa:3072 -nodes -days 365 \
        -subj '/CN=eShop WK19 test attachment storage' \
        -keyout "$temporary/key.pem" -out "$temporary/cert.pem"
    thumbprint=$(openssl x509 -in "$temporary/cert.pem" -noout -fingerprint -sha1 | cut -d= -f2 | tr -d :)
    openssl pkcs12 -export -in "$temporary/cert.pem" -inkey "$temporary/key.pem" \
        -out "attachment-store/$thumbprint.pfx" -passout pass:
    printf '%s\n' "$thumbprint" > attachment-store/thumbprint
fi
export ATTACHMENT_CERT
ATTACHMENT_CERT=$(cat attachment-store/thumbprint)

# WK-20261208-13：全部应用统一随 RELEASE 标签构建（原 shop/basket/ordering/mockpay
# 固定 rc-android 旧镜像，tag 与内容无强绑定）；镜像 ID 逐行留痕，供 sync-release.py 核验。
for app in platform identity gateway web mockpay catalog shop basket ordering; do
    # 循环名单与 compose.yml 的 eshop-wk19-* 应用服务一一对应（9 个）。
    image=eshop-wk19-$app:$release
    if [[ ! -d publish/$app ]]; then
        echo "Missing publish/$app; stage all release components from the same commit (see README)." >&2
        exit 1
    fi
    if ! docker image inspect "$image" >/dev/null 2>&1; then
        docker build --tag "$image" --file "$PWD/Dockerfile" "$PWD/publish/$app"
    fi
    docker image inspect --format '{{index .RepoTags 0}} {{.Id}}' "$image"
done

docker compose config --quiet
docker compose up -d --wait --wait-timeout 180
docker compose exec -T postgres psql -X -v ON_ERROR_STOP=1 -U wk19 -d eshop_rental_wk19 < rental-sandbox.sql

ready=false
for _ in {1..30}; do
    if curl --fail --silent --max-time 4 --cacert tls/server.crt "https://$guest_ip/identity/.well-known/openid-configuration" >/dev/null \
        && curl --fail --silent --max-time 4 --cacert tls/server.crt "https://$guest_ip/health" >/dev/null \
        && docker compose exec -T ingress wget -qO- http://platform:8080/health >/dev/null; then
        ready=true
        break
    fi
    sleep 2
done
if [[ $ready != true ]]; then
    echo 'The preproduction identity, Web or platform endpoint did not become ready.' >&2
    exit 1
fi

printf 'RELEASE=%s\nPREPROD_IP=%s\nATTACHMENT_CERT=%s\n' \
    "$RELEASE" "$PREPROD_IP" "$ATTACHMENT_CERT" > release.env
docker compose ps
