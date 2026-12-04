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

echo "### case 1: silent IHWindowClass keepalive (single window)"
kill_clients
printf 'Mode=client\nDebugLog=1\n' > "$CFG"
KEYS=$(mktemp /tmp/caffeine-keys.XXXXXX.log)
start_client "$KEYS" 20
sleep 6
wine "$APP" --once --mode client --config "Z:$CFG" > "$OUT" 2>&1
rc=$?
sleep 1
echo "=== silent single (exit $rc) ==="
tr -d '\r' < "$OUT" | grep -v '^$'
echo "--- key messages received by the fake client ---"
tr -d '\r' < "$KEYS"
if tr -d '\r' < "$OUT" | grep -q 'silent keepalive to 1/1 session(s)' && grep -q 'KEYDOWN vk=126' "$KEYS"; then
    echo "PASS: F15 reached IHWindowClass silently"
else
    echo "FAIL: no F15 at IHWindowClass"
fi
kill_clients

echo "### case 2: silent IHWindowClass keepalive across multiple windows"
printf 'Mode=client\nDebugLog=1\n' > "$CFG"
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
if tr -d '\r' < "$OUT" | grep -q 'silent keepalive to 2/2 session(s)' \
   && grep -q 'KEYDOWN vk=126' "$KEYS_A" && grep -q 'KEYDOWN vk=126' "$KEYS_B"; then
    echo "PASS: F15 reached both session IHWindowClass targets in one tick"
else
    echo "FAIL: a session window missed silent delivery"
fi
kill_clients

echo "### case 3: minimized session window receives silent WM_SETFOCUS -> F15 -> WM_KILLFOCUS without restore"
printf 'Mode=client\nDebugLog=1\n' > "$CFG"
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
   && grep -q 'SETFOCUS' "$KEYS" \
   && grep -q 'KEYDOWN vk=126' "$KEYS" \
   && grep -q 'KILLFOCUS' "$KEYS" \
   && ! grep -q 'state=Normal' "$KEYS"; then
    echo "PASS: F15 reached minimized IHWindowClass silently without restoring"
else
    echo "FAIL: minimized window missed silent keepalive or restored unexpectedly"
fi
kill_clients
