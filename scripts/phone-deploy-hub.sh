#!/bin/bash
# Runs as root in the phone's Debian chroot: installs the hub from ~/hubdeploy,
# registers it with the boot watchdog, (re)starts it and checks it answers.
set -e
H=$(getent passwd "${SUDO_USER:-root}" | cut -d: -f6)
S=$H/hubdeploy
D=/opt/ctrldeck-hub
# the boot watchdog's list of starters: /data/server on phones whose /data/adb is
# file-encrypted for SSH sessions, else /data/adb/debian
LIST=/proc/1/root/data/server/services.list
[ -f "$LIST" ] || LIST=/proc/1/root/data/adb/debian/services.list

pkill -f "^$D/CtrlDeck.Hub" 2>/dev/null && sleep 2 || true
install -d -m 755 $D
install -m 755 $S/CtrlDeck.Hub $D/CtrlDeck.Hub
rm -rf $D/wwwroot && cp -r $S/wwwroot $D/wwwroot
install -m 755 $S/start-ctrldeck-hub /usr/local/sbin/start-ctrldeck-hub
grep -q start-ctrldeck-hub $LIST || echo /usr/local/sbin/start-ctrldeck-hub >> $LIST
echo "--- services.list"; cat $LIST

/usr/local/sbin/start-ctrldeck-hub
for i in $(seq 1 30); do curl -fsS -m 2 http://127.0.0.1:7700/healthz >/dev/null 2>&1 && break; sleep 1; done
echo "--- healthz: $(curl -fsS -m 2 http://127.0.0.1:7700/healthz 2>&1)"
echo "--- index: $(curl -fsS -m 2 http://127.0.0.1:7700/ | grep -o '<title>[^<]*</title>')"
pid=$(pgrep -f "^$D/CtrlDeck.Hub" | head -1)
echo "--- hub pid $pid, memory: $(awk '/VmRSS/ {printf "%d MB", $2/1024}' /proc/$pid/status)"
ss -ltnp | grep ':7700 '
tail -5 /var/log/ctrldeck-hub.log
rm -rf $S
