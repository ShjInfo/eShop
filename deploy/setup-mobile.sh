#!/usr/bin/env bash
set -euo pipefail

: "${ACME_EMAIL:?Set ACME_EMAIL to the ACME contact address}"
mobile_host=${MOBILE_HOST:-m.jieshanghui.cn}
grpc_host=${GRPC_HOST:-grpc.jieshanghui.cn}
source_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
site=/etc/nginx/conf.d/eshop-mobile-public.conf
webroot=/var/www/eshop-acme

if (( EUID != 0 )); then
    echo "Run this script as root." >&2
    exit 1
fi
for host in "$mobile_host" "$grpc_host"; do
    if [[ ! $host =~ ^([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?$ ]]; then
        echo "Expected a DNS hostname: $host" >&2
        exit 1
    fi
done
if [[ ${mobile_host,,} == ${grpc_host,,} ]]; then
    echo "Mobile HTTP and basket gRPC require different configured hostnames." >&2
    exit 1
fi

command -v nginx >/dev/null
command -v certbot >/dev/null
install -d -m 0755 "$webroot"
marker='# Managed by eShop setup-mobile.sh'
if [[ -L $site ]] || { [[ -e $site ]] && ! grep -Fxq "$marker" "$site"; }; then
    echo "Refusing to overwrite unmanaged config: $site" >&2
    exit 1
fi

scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
nginx -T > "$scratch/nginx-current" 2> "$scratch/nginx-diagnostics"
awk -v managed="$site" '
    /^# configuration file / { own = ($0 == "# configuration file " managed ":") }
    !own { print }
' "$scratch/nginx-current" > "$scratch/nginx-unmanaged"
for host in "$mobile_host" "$grpc_host"; do
    if awk -v host="$host" '
        /^[[:space:]]*server_name[[:space:]]/ {
            gsub(/;/, " "); for (i = 2; i <= NF; i++) if (tolower($i) == tolower(host)) found = 1
        }
        END { exit !found }
    ' "$scratch/nginx-unmanaged"; then
        echo "An unmanaged Nginx site already declares $host. Migrate it before running setup." >&2
        exit 1
    fi
done

apply_site() {
    local candidate=$1
    if [[ -f $site ]] && cmp -s "$candidate" "$site"; then
        return
    fi
    if [[ -f $site ]]; then
        cp -- "$site" "$scratch/previous"
    else
        rm -f -- "$scratch/previous"
    fi
    install -m 0644 "$candidate" "$site.new"
    mv -f -- "$site.new" "$site"
    if nginx -t && nginx -s reload; then
        return
    fi
    if [[ -f $scratch/previous ]]; then
        install -m 0644 "$scratch/previous" "$site"
    else
        rm -f -- "$site"
    fi
    return 1
}

printf '%s\n' "$marker" > "$scratch/http"
cat >> "$scratch/http" <<EOF
server {
    listen 80;
    server_name $mobile_host $grpc_host;
    location ^~ /.well-known/acme-challenge/ { root $webroot; }
    location / { return 301 https://\$host\$request_uri; }
}
EOF

render_site() {
    cp -- "$scratch/http" "$scratch/site"
    local host template
    for template in nginx-mobile nginx-grpc; do
        host=$mobile_host
        [[ $template == nginx-grpc ]] && host=$grpc_host
        if [[ -s /etc/letsencrypt/live/$host/fullchain.pem && -s /etc/letsencrypt/live/$host/privkey.pem ]]; then
            sed "s/@HOST@/$host/g" "$source_dir/$template.conf.template" >> "$scratch/site"
        fi
    done
}

render_site
apply_site "$scratch/site"
for host in "$mobile_host" "$grpc_host"; do
    certbot certonly --webroot --webroot-path "$webroot" --non-interactive --agree-tos \
        --email "$ACME_EMAIL" --cert-name "$host" --keep-until-expiring -d "$host"
done
render_site
apply_site "$scratch/site"
nginx -t
