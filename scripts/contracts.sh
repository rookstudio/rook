#!/usr/bin/env bash
# The second record of every approved public surface, independent of the approval test that
# regenerates it. A change needs both files: the baseline and this lock. That makes a public
# surface change a visible decision instead of a side effect of running a test with an update flag.
#
#   scripts/contracts.sh verify
#   scripts/contracts.sh update <package> --reason "why" [--version N] [--adr docs/adr/NNNN-x.md]
#   scripts/contracts.sh freeze --confirm [--adr docs/adr/NNNN-x.md]
#   scripts/contracts.sh status
set -euo pipefail
cd "$(dirname "$0")/.."

LOCK=contracts.lock.json
fail() { printf '\n\033[31mCONTRACT FAILED\033[0m — %s\n' "$*" >&2; exit 1; }
command -v jq >/dev/null 2>&1 || fail 'jq is required'
if command -v sha256sum >/dev/null 2>&1; then
  sha256_of() { sha256sum "$1" | awk '{print $1}'; }
elif command -v shasum >/dev/null 2>&1; then
  sha256_of() { shasum -a 256 "$1" | awk '{print $1}'; }
else
  fail 'sha256sum or shasum is required'
fi
[ -f "$LOCK" ] || fail "missing $LOCK"


shape() {
  jq -e '
    (.schemaVersion == 1) and
    (.contracts | type == "object" and length > 0) and
    all(.contracts[];
      (.state == "unstable" or .state == "frozen") and
      (.version | type == "number" and . >= 1 and . == floor) and
      (.file | type == "string" and length > 0) and
      (.sha256 | type == "string") and
      (.lastDecision.reason | type == "string" and length > 0) and
      (.lastDecision.version == .version)
    )
  ' "$LOCK" >/dev/null || fail "$LOCK has an invalid shape"
}

verify_lock() {
  shape
  local package file expected actual state adr
  while IFS= read -r package; do
    file=$(jq -r --arg p "$package" '.contracts[$p].file' "$LOCK")
    expected=$(jq -r --arg p "$package" '.contracts[$p].sha256' "$LOCK")
    state=$(jq -r --arg p "$package" '.contracts[$p].state' "$LOCK")
    [ -f "$file" ] || fail "$package: approved file is missing: $file"
    actual=$(sha256_of "$file")
    [ "$actual" = "$expected" ] || fail \
      "$package: approved surface changed without a lock decision.
  file:     $file
  approved: $actual
  recorded: $expected
Update deliberately: scripts/contracts.sh update $package --reason '...'"
    if [ "$state" = frozen ]; then
      adr=$(jq -r --arg p "$package" '.contracts[$p].lastDecision.adr // empty' "$LOCK")
      [ -n "$adr" ] || fail "$package is frozen but has no ADR"
      case "$adr" in docs/adr/*.md) ;; *) fail "$package ADR must live under docs/adr/: $adr" ;; esac
      [ -f "$adr" ] || fail "$package names missing ADR: $adr"
    fi
  done < <(jq -r '.contracts | keys[]' "$LOCK")
  printf 'contracts: %s packages verified\n' "$(jq -r '.contracts | length' "$LOCK")"
}

update_lock() {
  [ $# -ge 1 ] || fail 'usage: contracts.sh update <package> --reason TEXT [--version N] [--adr PATH]'
  local package=$1 reason="" adr="" version="" current new file sha tmp
  shift
  while [ $# -gt 0 ]; do
    case "$1" in
      --reason) [ $# -ge 2 ] || fail '--reason needs a value'; reason=$2; shift 2 ;;
      --adr) [ $# -ge 2 ] || fail '--adr needs a path'; adr=$2; shift 2 ;;
      --version) [ $# -ge 2 ] || fail '--version needs a number'; version=$2; shift 2 ;;
      *) fail "unknown update option: $1" ;;
    esac
  done
  [ -n "$reason" ] || fail 'a contract change needs --reason'
  jq -e --arg p "$package" '.contracts[$p]' "$LOCK" >/dev/null 2>&1 \
    || fail "unknown package: $package"
  current=$(jq -r --arg p "$package" '.contracts[$p].version' "$LOCK")
  new=${version:-$current}
  case "$new" in ''|*[!0-9]*) fail 'contract version must be an integer' ;; esac

  state=$(jq -r --arg p "$package" '.contracts[$p].state' "$LOCK")
  if [ "$state" = frozen ]; then
    [ "${ROOK_CONTRACT_CHANGE:-0}" = 1 ] || fail \
      'frozen contract: set ROOK_CONTRACT_CHANGE=1 after writing the ADR and deciding the bump'
    [ -n "$adr" ] || fail 'frozen contract: --adr docs/adr/NNNN-x.md is required'
    case "$adr" in docs/adr/*.md) ;; *) fail "frozen contract: ADR must live under docs/adr/: $adr" ;; esac
    [ -f "$adr" ] || fail "frozen contract: ADR does not exist: $adr"
    [ "$new" -gt "$current" ] || fail \
      "frozen contract: version must increase ($current -> $new)"
  else
    [ "$new" -ge "$current" ] || fail "version cannot decrease ($current -> $new)"
  fi

  file=$(jq -r --arg p "$package" '.contracts[$p].file' "$LOCK")
  [ -f "$file" ] || fail "$package: approved file is missing: $file"
  sha=$(sha256_of "$file")
  tmp=$(mktemp)
  jq --arg p "$package" --arg sha "$sha" --arg reason "$reason" --arg adr "$adr" \
     --arg date "$(date -u +%F)" --argjson version "$new" '
    .contracts[$p].sha256 = $sha
    | .contracts[$p].version = $version
    | .contracts[$p].lastDecision = {
        date: $date,
        reason: $reason,
        adr: $adr,
        version: $version
      }
  ' "$LOCK" > "$tmp"
  mv "$tmp" "$LOCK"
  printf 'contracts: %s updated (version %s, %s)\n' "$package" "$new" "$sha"
}

freeze_lock() {
  [ "${1:-}" = --confirm ] || fail 'freeze requires --confirm'
  shift
  local adr="" package current effective tmp
  while [ $# -gt 0 ]; do
    case "$1" in
      --adr) [ $# -ge 2 ] || fail '--adr needs a path'; adr=$2; shift 2 ;;
      *) fail "unknown freeze option: $1" ;;
    esac
  done
  while IFS= read -r package; do
    current=$(jq -r --arg p "$package" '.contracts[$p].lastDecision.adr // empty' "$LOCK")
    effective=${current:-$adr}
    [ -n "$effective" ] || fail \
      "$package has no ADR; pass --adr docs/adr/NNNN-freeze.md so every frozen surface names a decision"
    case "$effective" in docs/adr/*.md) ;; *) fail "$package ADR must live under docs/adr/: $effective" ;; esac
    [ -f "$effective" ] || fail "$package names missing ADR: $effective"
  done < <(jq -r '.contracts | keys[]' "$LOCK")

  tmp=$(mktemp)
  jq --arg adr "$adr" '
    .contracts |= with_entries(
        .value.state = "frozen"
        | if ((.value.lastDecision.adr // "") == "") and ($adr != "")
          then .value.lastDecision.adr = $adr
          else . end
      )
  ' "$LOCK" > "$tmp"
  mv "$tmp" "$LOCK"
  verify_lock
  printf 'contracts: frozen\n'
}

status_lock() {
  shape
  printf '%-28s %-10s %-8s %s\n' PACKAGE STATE VERSION FILE
  while IFS= read -r package; do
    printf '%-28s %-10s %-8s %s\n' "$package" \
      "$(jq -r --arg p "$package" '.contracts[$p].state' "$LOCK")" \
      "$(jq -r --arg p "$package" '.contracts[$p].version' "$LOCK")" \
      "$(jq -r --arg p "$package" '.contracts[$p].file' "$LOCK")"
  done < <(jq -r '.contracts | keys[]' "$LOCK")
}

case "${1:-}" in
  verify) shift; [ $# -eq 0 ] || fail 'verify takes no arguments'; verify_lock ;;
  update) shift; update_lock "$@" ;;
  freeze) shift; freeze_lock "$@" ;;
  status) shift; [ $# -eq 0 ] || fail 'status takes no arguments'; status_lock ;;
  *)
    cat >&2 <<'EOF'
usage: scripts/contracts.sh verify
       scripts/contracts.sh update <package> --reason TEXT [--version N] [--adr PATH]
       scripts/contracts.sh freeze --confirm [--adr PATH]
       scripts/contracts.sh status
EOF
    exit 2
    ;;
esac
