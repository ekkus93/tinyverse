#!/usr/bin/env bash
# Builds scripts/compat/OldClient.cs against the generated C# of an earlier revision (namespace renamed to
# Tinyverse.ProtoOld) and the current generated C#, with the .NET SDK bundled with the Unity editor (offline:
# csc and the reference assemblies only, no NuGet), then runs it against a fresh world on the given server.
#
# Usage: scripts/compat/old-client.sh <old-revision> <tinyverse-server> <work-dir>
set -uo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
export TMPDIR="$root/tmp"
rev="${1:?old revision}"
server="${2:?server binary}"
work="${3:?work dir}"
mkdir -p "$work/src" "$work/bin"

version="$(sed -n 's/^m_EditorVersion: //p' "$root/client/ProjectSettings/ProjectVersion.txt")"
sdk="${DOTNET_SDK_ROOT:-$HOME/Unity/Hub/Editor/$version/Editor/Data/DotNetSdk}"
dotnet="$sdk/dotnet"
csc="$(ls "$sdk"/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | tail -1)"
refs="$(ls -d "$sdk"/packs/Microsoft.NETCore.App.Ref/*/ref/net8.0 2>/dev/null | tail -1)"
runtime="$(ls "$sdk/shared/Microsoft.NETCore.App" 2>/dev/null | tail -1)"
if [ ! -x "$dotnet" ] || [ -z "$csc" ] || [ -z "$refs" ] || [ -z "$runtime" ]; then
  echo "no .NET SDK at $sdk (set DOTNET_SDK_ROOT)" >&2
  exit 1
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_HOME="$work"

gen=client/Assets/Tinyverse/Proto/Generated
for f in Client Common Server; do
  git -C "$root" show "$rev:$gen/$f.cs" | sed -E 's/Tinyverse\.Proto\b/Tinyverse.ProtoOld/g' >"$work/src/Old$f.cs" || exit 1
  cp "$root/$gen/$f.cs" "$work/src/New$f.cs"
done
protobuf="$root/client/Assets/Plugins/Google.Protobuf/Google.Protobuf.dll"
cp "$protobuf" "$work/bin/"
"$dotnet" "$csc" -nologo -nowarn:CS1591,CS0612,CS0618,CS1701 -langversion:latest -target:exe -out:"$work/bin/OldClient.dll" \
  $(printf -- '-r:%s ' "$refs"/*.dll) -r:"$protobuf" "$root/scripts/compat/OldClient.cs" "$work"/src/*.cs \
  >"$work/csc.log" 2>&1 || { cat "$work/csc.log"; exit 1; }
cat >"$work/bin/OldClient.runtimeconfig.json" <<JSON
{ "runtimeOptions": { "tfm": "net8.0", "framework": { "name": "Microsoft.NETCore.App", "version": "$runtime" } } }
JSON

world="$work/world"
"$server" init "$world" --name "Compat" >/dev/null 2>&1 || { echo "init failed" >&2; exit 1; }
"$server" run "$world" --port 0 --bind 127.0.0.1 >"$work/server.log" 2>&1 &
pid=$!
trap 'kill "$pid" 2>/dev/null; wait "$pid" 2>/dev/null' EXIT
url=""
for _ in $(seq 100); do
  url="$(grep -o 'ws://[^ ]*' "$work/server.log" | head -1)"
  [ -n "$url" ] && break
  sleep 0.1
done
[ -n "$url" ] || { cat "$work/server.log"; exit 1; }
"$dotnet" "$work/bin/OldClient.dll" "$url" "$(tr -d '[:space:]' <"$world/owner.token")"
status=$?
[ $status -eq 0 ] || { echo "server log:"; tail -20 "$work/server.log"; }
exit $status
