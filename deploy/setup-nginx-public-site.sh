#!/usr/bin/env bash
set -euo pipefail

name=$1
shift
case "$name" in gateway|mobile) ;; *) echo "Unknown site: $name" >&2; exit 2;; esac

migrate=false
if [[ $# == 1 && $1 == --migrate-existing ]]; then
    migrate=true
elif [[ $# != 0 ]]; then
    echo "Usage: setup-$name [--migrate-existing]" >&2
    exit 2
fi
if (( EUID != 0 )); then
    echo 'Run this script as root.' >&2
    exit 1
fi

site="/etc/nginx/conf.d/eshop-$name-public.conf"
legacy="/etc/nginx/sites-enabled/$name"
source="/etc/nginx/sites-available/$name"
marker="# Managed by eShop public site setup: $name"

exec 9>/run/lock/eshop-nginx-sites.lock
flock 9
if [[ -e $site || -L $site ]]; then
    if [[ ! -L $site && -f $site ]] && grep -Fxq "$marker" "$site" &&
       [[ ! -e $legacy && ! -L $legacy ]]; then
        echo "Already managed, no changes: $site"
        exit 0
    fi
    echo "Unmanaged or conflicting site: $site. Review and migrate it manually." >&2
    exit 1
fi
if ! $migrate; then
    echo "Review $legacy, then run this script with --migrate-existing." >&2
    exit 1
fi
if [[ ! -L $legacy || ! -f $source || -L $source ||
      $(readlink -f -- "$legacy") != "$source" ]]; then
    echo "Expected $legacy to link to $source. Review the live site before migrating." >&2
    exit 1
fi

nginx -t
umask 077
backup=$(mktemp -d "/root/nginx-backup-$(date +%F-%H%M%S)-XXXXXX")
cp -a -- /etc/nginx/. "$backup/"
printf 'Nginx backup: %s\n' "$backup"

link=$(readlink -- "$legacy")
candidate=$(mktemp "/etc/nginx/conf.d/.eshop-$name-XXXXXX")
published=false
unlinked=false
committed=false
cleanup() {
    local result=$?
    if ! $committed; then
        if $published; then rm -f -- "$site"; fi
        if $unlinked; then ln -s -- "$link" "$legacy"; fi
    fi
    rm -f -- "$candidate"
    return "$result"
}
trap cleanup EXIT

{
    printf '%s\n' "$marker"
    cat -- "$source"
} > "$candidate"
chmod --reference="$source" "$candidate"
chown --reference="$source" "$candidate"
mv -- "$candidate" "$site"
published=true
unlink "$legacy"
unlinked=true
nginx -t
nginx -s reload
committed=true
printf 'Migrated %s to %s\n' "$legacy" "$site"
