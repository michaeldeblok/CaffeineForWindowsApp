#!/usr/bin/env bash
# Proves the client keepalive path without an AVD session: stand-in msrdc.exe windows
# open, the keepalive runs with --once, and the script checks which key messages arrived.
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
OUT=$(mktemp /tmp/caffeine-out.XXXXXX.log)
CFG=$(mktemp /tmp/caffeine-cfg.XXXXXX.ini)

cleanup() {
    pkill -f 'msrdc\.exe' 2>/dev/null
    [ -n "${XVFB_PID:-}" ] && kill "$XVFB_PID" 2>/dev/null
    rm -f "$OUT" "$CFG" /tmp/caffeine-keys*.log 2>/dev/null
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

# Killing the wine loader leaves the Windows process alive, and a leftover client keeps
# writing to its old log path, so no case can trust counts until the slate is clean.
kill_clients() {
    pkill -f 'msrdc\.exe' 2>/dev/null
    sleep 2
}

start_client() {
    # start_client <log> <lifetime-seconds> [minimize-after-seconds]
    wine "$CLIENT" "Z:$1" "$2" "${3:-}" >/dev/null 2>&1 &
}

echo "### case 1: posted message only"
kill_clients
printf 'Mode=client\nClientFallbackToSendInput=0\nDebugLog=1\n' > "$CFG"
KEYS=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
start_client "$KEYS" 20
sleep 6
wine "$APP" --once --mode client --config "Z:$CFG" > "$OUT" 2>&1
rc=$?
sleep 1
echo "=== postmessage (exit $rc) ==="
tr -d '\r' < "$OUT" | grep -v '^$'
echo "--- key messages received by the fake client ---"
tr -d '\r' < "$KEYS"
if tr -d '\r' < "$OUT" | grep -q '3/3 window(s)' && grep -q 'KEYDOWN vk=126' "$KEYS"; then
    echo "PASS: F15 reached the client window"
else
    echo "FAIL: no F15 at the client window"
fi
kill_clients

echo "### case 2: SendInput reaches every session window in one tick"
printf 'Mode=client\nClientFallbackToSendInput=1\nClientFallbackIdleSeconds=0\nClientMaxInputGapSeconds=9999\nDebugLog=1\n' > "$CFG"
KEYS_A=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
KEYS_B=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
start_client "$KEYS_A" 25
start_client "$KEYS_B" 25
sleep 7
wine "$APP" --once --mode client --config "Z:$CFG" > "$OUT" 2>&1
rc=$?
sleep 1
echo "=== multi-window (exit $rc) ==="
tr -d '\r' < "$OUT" | grep -v '^$'
echo "--- key messages received by client 1 ---"
tr -d '\r' < "$KEYS_A"
echo "--- key messages received by client 2 ---"
tr -d '\r' < "$KEYS_B"
if tr -d '\r' < "$OUT" | grep -q '6/6 window(s)' \
   && tr -d '\r' < "$OUT" | grep -q 'SendInput delivered to 2/2 window(s)' \
   && tr -d '\r' < "$OUT" | grep -q 'input-window' \
   && grep -q 'KEYDOWN vk=126' "$KEYS_A" && grep -q 'KEYDOWN vk=126' "$KEYS_B"; then
    echo "PASS: F15 reached both session windows in one tick through the input window"
else
    echo "FAIL: a session window missed the SendInput pass"
fi
kill_clients

echo "### case 3: minimized session window still receives posted keys"
printf 'Mode=client\nClientFallbackToSendInput=1\nClientFallbackIdleSeconds=0\nClientMaxInputGapSeconds=0\nClientRestoreMinimized=0\nDebugLog=1\n' > "$CFG"
KEYS=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
start_client "$KEYS" 20 2
sleep 6
wine "$APP" --once --mode client --config "Z:$CFG" > "$OUT" 2>&1
rc=$?
sleep 1
echo "=== minimized (exit $rc) ==="
tr -d '\r' < "$OUT" | grep -v '^$'
echo "--- key messages received by the fake client ---"
tr -d '\r' < "$KEYS"
if tr -d '\r' < "$OUT" | grep -q '1 minimized' \
   && tr -d '\r' < "$OUT" | grep -q 'SendInput skipped' \
   && grep -q 'KEYDOWN vk=126' "$KEYS"; then
    echo "PASS: F15 reached the minimized window and SendInput correctly held back"
else
    echo "FAIL: minimized window missed the keepalive or SendInput ran anyway"
fi
kill_clients

echo "### case 4: gap enforcement feeds every window while the idle gate is closed"
printf 'Mode=client\nClientFallbackToSendInput=1\nClientFallbackIdleSeconds=9999\nClientMaxInputGapSeconds=240\nClientRestoreMinimized=1\nDebugLog=1\n' > "$CFG"
KEYS_A=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
KEYS_B=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
start_client "$KEYS_A" 25
start_client "$KEYS_B" 25 2
sleep 7
wine "$APP" --once --mode client --config "Z:$CFG" > "$OUT" 2>&1
rc=$?
sleep 1
echo "=== gap-fed (exit $rc) ==="
tr -d '\r' < "$OUT" | grep -v '^$'
echo "--- visible client ---"
tr -d '\r' < "$KEYS_A"
echo "--- minimized client (must show restored, then keys, then minimized) ---"
tr -d '\r' < "$KEYS_B"
if tr -d '\r' < "$OUT" | grep -q 'SendInput delivered to 1/1 window(s)' \
   && tr -d '\r' < "$OUT" | grep -q 'restored 1 minimized window' \
   && tr -d '\r' < "$OUT" | grep -qE 'input-window|[1-9] front' \
   && grep -q 'KEYDOWN vk=126' "$KEYS_A" \
   && grep -q 'KEYDOWN vk=126' "$KEYS_B" \
   && grep -q 'state=Normal' "$KEYS_B" \
   && grep -q 'state=Minimized' "$KEYS_B"; then
    echo "PASS: idle gate closed, both windows gap-fed, minimized one restored and re-minimized"
else
    echo "FAIL: gap enforcement or restore did not work"
fi
kill_clients
