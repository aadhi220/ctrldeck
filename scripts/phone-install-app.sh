#!/bin/bash
# Runs as root in the phone's Debian chroot: installs the CtrlDeck app (APK in
# ~/ctrldeck.apk) on Android, turns on Android's screen pinning and opens the deck.
# The deck pins itself when it opens; the phone keeps its own launcher.
set -e
H=$(getent passwd "${SUDO_USER:-root}" | cut -d: -f6)
A=/proc/1/root
# staging folder Android can read: /data/server on phones whose other /data folders are
# file-encrypted for SSH sessions, else /data/local/tmp
T=/data/server
[ -d $A$T ] || T=/data/local/tmp
cp $H/ctrldeck.apk $A$T/ctrldeck.apk
chmod 644 $A$T/ctrldeck.apk
chroot $A /system/bin/sh -c "
export PATH=/system/bin
pm install -r $T/ctrldeck.apk
rm $T/ctrldeck.apk
"
chroot $A /system/bin/sh -c '
export PATH=/system/bin
settings put secure lock_to_app_enabled 1
echo "--- screen pinning enabled: $(settings get secure lock_to_app_enabled)"
input keyevent KEYCODE_WAKEUP
am start -n app.ctrldeck.panel/.MainActivity > /dev/null
sleep 5
dumpsys window | grep -m1 -E "mCurrentFocus"
dumpsys activity activities | grep -m1 -iE "mLockTaskModeState|LockTaskModeState"
dumpsys power | grep -m1 -E "mWakefulness="
'
rm -f $H/ctrldeck.apk
