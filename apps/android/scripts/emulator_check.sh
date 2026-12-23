#!/usr/bin/env bash
# On a running emulator: the instrumented tests, then the release app (R8, shrunk) starts and stays up.
set -euo pipefail
cd "$(dirname "$0")/.."

./gradlew --no-daemon :app:connectedDebugAndroidTest

out=app/build/emulator
mkdir -p "$out"
adb uninstall red.mabu.klarbefund >/dev/null 2>&1 || true
tools="$ANDROID_HOME/build-tools/36.0.0"
# A throwaway key: this copy is only for the emulator.
key=$(mktemp -d)/emulator.p12
keytool -genkeypair -keystore "$key" -storetype PKCS12 -storepass emulator -alias emulator \
  -keyalg EC -groupname secp256r1 -validity 2 -dname "CN=emulator only"
"$tools/apksigner" sign --ks "$key" --ks-pass pass:emulator \
  --out "$out/release-emulator.apk" app/build/outputs/apk/release/app-release-unsigned.apk
adb install "$out/release-emulator.apk"
adb logcat -c
adb shell am start -W -n red.mabu.klarbefund/.MainActivity
sleep 15
adb logcat -d >"$out/logcat.txt"
rm "$out/release-emulator.apk"
if ! adb shell pidof red.mabu.klarbefund; then
  grep -A 30 'FATAL EXCEPTION' "$out/logcat.txt" || true
  echo "The release app is not running 15 seconds after its start." >&2
  exit 1
fi
adb shell dumpsys activity activities | grep -m1 -E 'ResumedActivity.*red.mabu.klarbefund'
echo "The release app runs on Android $(adb shell getprop ro.build.version.release)."
