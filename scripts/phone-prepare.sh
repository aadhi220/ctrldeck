#!/bin/bash
# Runs as root in the phone's Debian chroot: prepares folders and the hub config
# (with a fresh shared token if none exists yet). Prints only whether a token exists.
set -e
install -d -m 755 /opt/ctrldeck-hub
install -d -m 700 /etc/ctrldeck /var/lib/ctrldeck
if [ ! -s /etc/ctrldeck/hub.json ]; then
  tok=$(head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n')
  printf '{\n  "listen": "http://127.0.0.1:7700",\n  "token": "%s",\n  "dataDir": "/var/lib/ctrldeck",\n  "uiDir": null\n}\n' "$tok" > /etc/ctrldeck/hub.json
  chmod 600 /etc/ctrldeck/hub.json
  echo "hub.json created with a new token"
else
  echo "hub.json already present"
fi
ls -ld /opt/ctrldeck-hub /etc/ctrldeck /var/lib/ctrldeck
echo "--- runtime prerequisites"
ldd --version | head -1
for l in libstdc++.so.6 libgcc_s.so.1 libssl.so.3 libicuuc.so; do
  ls /usr/lib/aarch64-linux-gnu/$l* >/dev/null 2>&1 && echo "$l: yes" || echo "$l: no"
done
ss -ltn | grep -q ':7700 ' && echo "port 7700: IN USE" || echo "port 7700: free"
