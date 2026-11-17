#!/usr/bin/env bash
# 在云服务器上获取 frp 二进制（GitHub 不通，走镜像）
set -u
cd /tmp
ok=""
for V in 0.61.1 0.60.0 0.58.1 0.55.1 0.52.3; do
  for P in \
    "https://ghproxy.net/https://github.com/fatedier/frp/releases/download/v${V}/frp_${V}_linux_amd64.tar.gz" \
    "https://gh-proxy.com/https://github.com/fatedier/frp/releases/download/v${V}/frp_${V}_linux_amd64.tar.gz" \
    "https://ghfast.top/https://github.com/fatedier/frp/releases/download/v${V}/frp_${V}_linux_amd64.tar.gz" ; do
    echo "== try v${V} via ${P%%/https*}"
    if curl -fsSL --connect-timeout 8 -m 120 -o /tmp/frp.tgz "$P" 2>/dev/null; then
      if tar tzf /tmp/frp.tgz >/dev/null 2>&1; then
        echo "OK v${V}"
        ok="$V"
        break 2
      fi
    fi
  done
done

if [ -z "$ok" ]; then
  echo "FAILED: all mirrors failed"
  exit 1
fi

rm -rf /opt/frp /opt/frp_*_linux_amd64
tar xzf /tmp/frp.tgz -C /opt
mv /opt/frp_${ok}_linux_amd64 /opt/frp
chmod +x /opt/frp/frps
/opt/frp/frps --version
echo "DONE v${ok}"
