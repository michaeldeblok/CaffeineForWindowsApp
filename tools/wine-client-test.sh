#!/usr/bin/env bash
# Proves the client keepalive path without an AVD session: a stand-in msrdc.exe window
# opens, the keepalive runs with --once, and the script checks which key messages arrived.
#
#   tools/wine-client-test.sh
#
# Requires the Wine prefix from windows-desktop-utilities (wine32 + wine-mono MSI).
set -uo pipefail

REPO=$(cd "$(dirname "$0")/.." && pwd)
# Persistent prefix: a prefix under the 24h-pruned scratch dir loses wine-mono.
PREFIX=${WINEPREFIX:-$HOME/.cache/wine-net48-prefix}
DISPLAY_NUM=${DISPLAY_NUM:-:99}
APP="$REPO/bin/Release/net48/CaffeineForWindowsApp.exe"
CLIENT="$REPO/tools/TestClient/bin/Release/net48/msrdc.exe"
KEYS=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
OUT=$(mktemp /tmp/caffeine-out.XXXXXX.log)
CFG=$(mktemp /tmp/caffeine-cfg.XXXXXX.ini)

cleanup() {
    [ -n "${CLIENT_PID:-}" ] && kill "$CLIENT_PID" 2>/dev/null
    [ -n "${XVFB_PID:-}" ] && kill "$XVFB_PID" 2>/dev/null
    rm -f "$KEYS" "$OUT" "$CFG"
}
trap cleanup EXIT

for f in "$APP" "$CLIENT"; do
    [ -f "$f" ] || { echo "missing $f (build first)"; exit 2; }
done

Xvfb "$DISPLAY_NUM" -screen 0 1280x1024x24 >/dev/null 2>&1 &
XVFB_PID=$!
sleep 2
export DISPLAY=$DISPLAY_NUM
export WINEPREFIX=$PREFIX

run_case() {
    local name=$1 fallback=$2 idle=$3
    printf 'Mode=client\nClientFallbackToSendInput=%s\nClientFallbackIdleSeconds=%s\nDebugLog=1\n' \
        "$fallback" "$idle" > "$CFG"

    : > "$KEYS"
    wine "$CLIENT" "Z:$KEYS" 20 >/dev/null 2>&1 &
    CLIENT_PID=$!
    sleep 6

    wine "$APP" --once --mode client --config "Z:$CFG" > "$OUT" 2>&1
    local rc=$?
    sleep 1

    echo "=== $name (exit $rc) ==="
    tr -d '\r' < "$OUT" | grep -v '^$'
    echo "--- key messages received by the fake client ---"
    tr -d '\r' < "$KEYS"
    if grep -q 'KEYDOWN vk=126' "$KEYS"; then
        echo "PASS: F15 reached the client window"
    else
        echo "FAIL: no F15 at the client window"
    fi
    echo

    kill "$CLIENT_PID" 2>/dev/null
    wait "$CLIENT_PID" 2>/dev/null
    unset CLIENT_PID
    sleep 1
}

echo "### case 1: posted message only"
run_case "postmessage" 0 60

echo "### case 2: SendInput fallback allowed"
run_case "sendinput-fallback" 1 0

echo "### case 3: minimized session window still receives posted keys"
printf 'Mode=client\nClientFallbackToSendInput=1\nClientFallbackIdleSeconds=0\nDebugLog=1\n' > "$CFG"
: > "$KEYS"
wine "$CLIENT" "Z:$KEYS" 20 2 >/dev/null 2>&1 &
CLIENT_PID=$!
sleep 6

wine "$APP" --once --mode client --config "Z:$CFG" > "$OUT" 2>&1
rc=$?
sleep 1

echo "=== minimized (exit $rc) ==="
tr -d '\r' < "$OUT" | grep -v '^$'
echo "--- key messages received by the fake client ---"
tr -d '\r' < "$KEYS"
if grep -q 'KEYDOWN vk=126' "$KEYS" && grep -q 'minimized' "$OUT"; then
    echo "PASS: F15 reached the minimized window and SendInput correctly held back"
else
    echo "FAIL: minimized window missed the keepalive or SendInput ran anyway"
fi
