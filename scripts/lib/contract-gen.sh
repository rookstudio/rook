# Sourceable helper for scripts that need the shared canonical descriptor emitter in
# tools/Re.ContractGen. The tool binary is rebuilt when its sources (or the linked canonical
# emitter) are newer; build chatter goes to stderr so callers capturing stdout stay clean.
ROOK_SCRIPTS_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
ROOK_CONTRACTGEN_PROJECT="$ROOK_SCRIPTS_ROOT/tools/Re.ContractGen/Re.ContractGen.csproj"
ROOK_CONTRACTGEN_DLL="${ROOK_CONTRACTGEN_DLL:-$ROOK_SCRIPTS_ROOT/tools/Re.ContractGen/bin/Debug/net10.0/Re.ContractGen.dll}"

rook_dotnet_locked() {
  local lock="$ROOK_SCRIPTS_ROOT/workspace/with-build-lock.sh"
  if [ -x "$lock" ]; then
    MSBUILDDISABLENODEREUSE=1 "$lock" dotnet "$@"
  else
    MSBUILDDISABLENODEREUSE=1 dotnet "$@"
  fi
}

rook_contract_gen() {
  local stale=0
  if [ ! -f "$ROOK_CONTRACTGEN_DLL" ]; then
    stale=1
  elif [ "$ROOK_SCRIPTS_ROOT/src/Re.Modules/CanonicalModuleDescriptor.cs" -nt "$ROOK_CONTRACTGEN_DLL" ]; then
    stale=1
  elif find "$ROOK_SCRIPTS_ROOT/tools/Re.ContractGen" -maxdepth 1 -type f \
      \( -name '*.cs' -o -name '*.csproj' \) -newer "$ROOK_CONTRACTGEN_DLL" \
      -print -quit | grep -q .; then
    stale=1
  fi
  if [ "$stale" -eq 1 ]; then
    rook_dotnet_locked build "$ROOK_CONTRACTGEN_PROJECT" --nologo -v:q >&2 || return 1
  fi
  rook_dotnet_locked "$ROOK_CONTRACTGEN_DLL" "$@"
}
