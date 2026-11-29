#!/bin/bash
# Runs as root in the phone's Debian chroot: installs the CtrlDeck app (APK in
# ~/ctrldeck.apk) on Android, makes it the home app and brings it up.
set -e
H=$(getent passwd "${SUDO_USER:-root}" | cut -d: -f6)
A=/proc/1/root
cp $H/ctrldeck.apk $A/data/local/tmp/ctrldeck.apk
chmod 644 $A/data/local/tmp/ctrldeck.apk
chroot $A /system/bin/sh -c '
export PATH=/system/bin
pm install -r /data/local/tmp/ctrldeck.apk
rm /data/local/tmp/ctrldeck.apk
echo "--- previous home: $(cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.HOME | tail -1)"
cmd package set-home-activity app.ctrldeck.panel/.MainActivity
echo "--- home now: $(cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.HOME | tail -1)"
input keyevent KEYCODE_WAKEUP
input keyevent KEYCODE_HOME
sleep 4
dumpsys window | grep -m1 -E "mCurrentFocus|mFocusedApp"
dumpsys power | grep -m1 -E "mWakefulness="
'
rm -f $H/ctrldeck.apk
