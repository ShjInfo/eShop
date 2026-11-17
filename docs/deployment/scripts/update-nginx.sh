#!/usr/bin/env bash
set -e
F=/etc/nginx/sites-available/gateway
sed -i 's/server_name 1.94.227.232;/server_name jieshanghui.cn www.jieshanghui.cn 1.94.227.232;/' "$F"
nginx -t
systemctl reload nginx
echo "--- server_name now ---"
grep -n "server_name" "$F"
