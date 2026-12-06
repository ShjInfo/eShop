#!/usr/bin/env bash
set -euo pipefail
# 仅用于 release-aligned Staging lane 的私有测试 CA。
# 私钥只留在 VM 的 tls/ 目录，不提交、不复制到生产。
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
mkdir -p tls
if [ -s tls/ca.crt ] && [ -s tls/server.crt ]; then
    echo 'test CA and server certificate already exist'
    exit 0
fi
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/CN=localhost' \
    -addext 'basicConstraints=critical,CA:TRUE' \
    -addext 'keyUsage=critical,keyCertSign,cRLSign' \
    -keyout tls/ca.key -out tls/ca.crt
openssl req -newkey rsa:2048 -nodes -subj '/CN=localhost' \
    -keyout tls/server.key -out tls/server.csr
printf 'subjectAltName=DNS:localhost,IP:172.25.66.160\nbasicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\nextendedKeyUsage=serverAuth\n' > tls/server.ext
openssl x509 -req -in tls/server.csr -CA tls/ca.crt -CAkey tls/ca.key \
    -CAcreateserial -days 30 -out tls/server.crt -extfile tls/server.ext
chmod 600 tls/ca.key tls/server.key tls/server.crt tls/ca.crt
echo 'created test CA and server certificate'
