#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
HVC="${HVC:-$(command -v hvc 2>/dev/null || echo "$HOME/.local/bin/hvc")}"
HLC="${HLC:-$(command -v hlc 2>/dev/null || echo "$HOME/.local/bin/hlc")}"
HV_SHARE="${HV_SHARE:-$HOME/.local/share/hv-lang}"
BDIR="$REPO_ROOT/build/bin"
STAGE="/tmp/osmium_hv_stage"

mkdir -p "$BDIR"

echo "=== HV 1: check, build --attest, inspect-bc ==="
for w in osmium_agent_guard osmium_content_guard osmium_hv_selftest; do
  "$HVC" check "$REPO_ROOT/native/hv_workers/${w}.hlv" -I "$REPO_ROOT/native/hv_workers" --explain-flow --policy=strict
  "$HVC" build "$REPO_ROOT/native/hv_workers/${w}.hlv" -I "$REPO_ROOT/native/hv_workers" --attest --policy=strict -o "$BDIR/${w}"
  INSP="$("$HVC" inspect-bc "$BDIR/${w}")"
  echo "$INSP" | grep -q "VERIFIED OK"
  echo "$INSP" | grep -q "note_status   : VALID"
  echo "  [OK] $w attested and verified"
done

echo "=== HV 2: Live dual-plane self-test ==="
rm -rf "$STAGE" /tmp/osmium_hv_escape.txt
mkdir -p "$STAGE"
printf "osmintents 1\n" > "$STAGE/profile.txt"
printf "outside\n" > /tmp/osmium_hv_escape.txt

SELF_OUT="$("$BDIR/osmium_hv_selftest")"
echo "$SELF_OUT"
echo "$SELF_OUT" | grep -q "OSMIUM_HV_SANDBOX_OK"
echo "$SELF_OUT" | grep -q "OSMIUM_HV_STAGE_COMMIT_OK"
echo "$SELF_OUT" | grep -q "OSMIUM_HV_ENTROPY_REVOKED_OK"
echo "$SELF_OUT" | grep -q "OSMIUM_HV_PATH_ESCAPE_BLOCKED_OK"

EXPECTED_PROF=$'osmintents 1\nintent jump button'
ACTUAL_PROF="$(cat "$STAGE/profile.txt")"
if [ "$ACTUAL_PROF" != "$EXPECTED_PROF" ]; then
  echo "FAIL: unexpected profile.txt after entropy revoke:"
  echo "$ACTUAL_PROF"
  exit 1
fi

echo "=== HV 3: Workers fail closed without host channel ==="
set +e
"$BDIR/osmium_agent_guard" >/dev/null 2>&1
AG_RC=$?
"$BDIR/osmium_content_guard" >/dev/null 2>&1
CG_RC=$?
set -e
if [ "$AG_RC" -ne 62 ] || [ "$CG_RC" -ne 62 ]; then
  echo "FAIL: expected exit 62 without host channel (got agent=$AG_RC content=$CG_RC)"
  exit 1
fi
echo "  [OK] workers fail closed (exit 62)"

echo "=== HV 4: Live host <-> dual-plane worker IPC ==="
HOST_BIN="$REPO_ROOT/build/bin/osmium_hv_host_test"
"$HLC" -O2 -I "$HV_SHARE" "$REPO_ROOT/tests/hv_workers_host.hln" "$HV_SHARE/lib/hv_os.o" -o "$HOST_BIN"
HOST_OUT="$(cd "$REPO_ROOT" && "$HOST_BIN")"
echo "$HOST_OUT"
echo "$HOST_OUT" | grep -q "AGENT_GUARD_HOST_OK"
echo "$HOST_OUT" | grep -q "CONTENT_GUARD_HOST_OK"

test -f "$STAGE/agent_report.txt"
test -f "$STAGE/imported_intents.txt"
test -f "$STAGE/imported_en.pairs"
test ! -f "$STAGE/../escape.txt"
if ls -A "$STAGE" | grep -q '^\.hv_stage\.'; then
  echo "FAIL: leaked staged shadow file in $STAGE"
  exit 1
fi

echo "ALL OSMIUM HV WORKER TESTS PASSED"
rm -rf "$STAGE" /tmp/osmium_hv_escape.txt
