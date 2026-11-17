#!/usr/bin/env bash
# 配置 frps + 自签证书 + Nginx 反代 8080（IP 阶段）
set -e

TOKEN=$(openssl rand -hex 24)
PANELPW=$(openssl rand -hex 12)

mkdir -p /opt/frp
cat > /opt/frp/frps.toml <<EOF
bindPort = 7000
proxyBindAddr = "127.0.0.1"
auth.method = "token"
auth.token = "${TOKEN}"
webServer.addr = "127.0.0.1"
webServer.port = 7500
webServer.user = "admin"
webServer.password = "${PANELPW}"
transport.maxPoolCount = 10
log.to = "/var/log/frps.log"
log.level = "info"
log.maxDays = 7
EOF

cat > /etc/systemd/system/frps.service <<'EOF'
[Unit]
Description=frps
After=network.target

[Service]
Type=simple
ExecStart=/opt/frp/frps -c /opt/frp/frps.toml
Restart=always
RestartSec=5
LimitNOFILE=1048576

[Install]
WantedBy=multi-user.target
EOF

systemctl daemon-reload
systemctl enable --now frps

# 自签证书（含 IP SAN）
mkdir -p /etc/nginx/ssl/ip
if [ ! -f /etc/nginx/ssl/ip/fullchain.pem ]; then
  openssl req -x509 -newkey rsa:2048 -nodes -days 825 \
    -keyout /etc/nginx/ssl/ip/privkey.pem \
    -out /etc/nginx/ssl/ip/fullchain.pem \
    -subj "/CN=1.94.227.232" \
    -addext "subjectAltName=IP:1.94.227.232" 2>/dev/null
fi

cat > /etc/nginx/sites-available/gateway <<'EOF'
server {
    listen 80;
    server_name 1.94.227.232;
    return 301 https://$host$request_uri;
}

server {
    listen 443 ssl http2;
    server_name 1.94.227.232;

    ssl_certificate     /etc/nginx/ssl/ip/fullchain.pem;
    ssl_certificate_key /etc/nginx/ssl/ip/privkey.pem;

    client_max_body_size 512m;
    proxy_read_timeout 120s;
    proxy_send_timeout 120s;
    proxy_connect_timeout 10s;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto https;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
    }
}
EOF

rm -f /etc/nginx/sites-enabled/default
ln -sf /etc/nginx/sites-available/gateway /etc/nginx/sites-enabled/gateway
nginx -t
systemctl reload nginx

echo "TOKEN=${TOKEN}"
echo "PANELPW=${PANELPW}"
systemctl is-active frps nginx
