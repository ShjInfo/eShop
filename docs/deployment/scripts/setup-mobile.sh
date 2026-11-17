#!/usr/bin/env bash
set -euo pipefail

# 1) 移动端入口：m.jieshanghui.cn -> 127.0.0.1:11632 (mobile-bff)
cat > /etc/nginx/sites-available/mobile <<'EOF'
server {
    listen 80;
    server_name m.jieshanghui.cn;

    client_max_body_size 128m;
    proxy_read_timeout 120s;
    proxy_send_timeout 120s;

    location / {
        proxy_pass http://127.0.0.1:11632;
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

ln -sf /etc/nginx/sites-available/mobile /etc/nginx/sites-enabled/mobile
nginx -t
systemctl reload nginx

# 2) 证书（HTTP-01 已验证可用）
certbot --nginx -d m.jieshanghui.cn --non-interactive --agree-tos \
  -m admin@jieshanghui.cn --redirect

echo "--- after ---"
grep -n "server_name\|ssl_certificate " /etc/nginx/sites-available/mobile | head -6
