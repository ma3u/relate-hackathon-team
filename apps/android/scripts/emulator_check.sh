#!/usr/bin/env bash
# On a running emulator: the instrumented tests, then the release app (R8, shrunk) starts and stays up.
set -euo pipefail
cd "$(dirname "$0")/.."

./gradlew --no-daemon :app:connectedDebugAndroidTest

out=app/build/emulator
mkdir -p "$out"
adb uninstall red.mabu.klarbefund >/dev/null 2>&1 || true
tools="$ANDROID_HOME/build-tools/36.0.0"
"$tools/apksigner" sign --ks "$HOME/.android/debug.keystore" --ks-pass pass:android \
  --out "$out/release-debug-signed.apk" app/build/outputs/apk/release/app-release-unsigned.apk
adb install "$out/release-debug-signed.apk"
adb logcat -c
adb shell am start -W -n red.mabu.klarbefund/.MainActivity
sleep 15
adb logcat -d >"$out/logcat.txt"
rm "$out/release-debug-signed.apk"
if ! adb shell pidof red.mabu.klarbefund; then
  grep -A 30 'FATAL EXCEPTION' "$out/logcat.txt" || true
  echo "The release app is not running 15 seconds after its start." >&2
  exit 1
fi
adb shell dumpsys activity activities | grep -m1 -E 'ResumedActivity.*red.mabu.klarbefund'
echo "The release app runs on Android $(adb shell getprop ro.build.version.release)."
