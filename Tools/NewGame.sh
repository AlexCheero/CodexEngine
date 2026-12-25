#!/usr/bin/env bash
# Makes a new game from Templates/CodexGame, with this engine as a submodule. Installs nothing.
#   NewGame.sh <Name> [folder] [--engine-url <git url>] [--engine <folder>]
# The name: letters and digits, a letter first. The folder: new or empty (else ./<Name>). --engine-url: where the submodule comes from
# (else this checkout's origin). --engine: uses an engine checkout that is there already in place of a submodule.
# Needs git and a .NET 10 SDK. The game itself runs on Windows; it builds here too.
set -euo pipefail
own=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
name='' path='' url='' engine=''
while [ $# -gt 0 ]; do
    case $1 in
        --engine-url) url=${2:?--engine-url takes a url}; shift 2 ;;
        --engine) engine=${2:?--engine takes a folder}; shift 2 ;;
        -*) echo "$1 is not known" >&2; exit 2 ;;
        *) if [ -z "$name" ]; then name=$1; elif [ -z "$path" ]; then path=$1; else echo "one name and one folder" >&2; exit 2; fi; shift ;;
    esac
done
[[ $name =~ ^[A-Za-z][A-Za-z0-9]*$ ]] || { echo "NewGame.sh <Name> [folder]: the name is letters and digits, a letter first" >&2; exit 2; }
path=${path:-$name}
if [ -d "$path" ] && [ -n "$(ls -A "$path")" ]; then echo "$path is there and not empty" >&2; exit 2; fi
place=Engine/
if [ -n "$engine" ]; then
    [ -f "$engine/CodexEngine.sln" ] || { echo "$engine is no engine checkout" >&2; exit 2; }
    mkdir -p "$path"
    place=$(realpath --relative-to="$path" "$engine")/
elif [ -z "$url" ]; then
    url=$(git -C "$own" remote get-url origin) || { echo "this checkout has no origin: --engine-url or --engine" >&2; exit 2; }
fi

# (a folder for the template engine's own files, so that nothing stays installed for this user)
hive=$(mktemp -d)
trap 'rm -rf "$hive"' EXIT
dotnet new install "$own/Templates/CodexGame" --debug:custom-hive "$hive" > /dev/null
dotnet new codex-game --name "$name" --output "$path" --engine "$place" --debug:custom-hive "$hive"

git -C "$path" init --quiet
git -C "$path" lfs install --local > /dev/null 2>&1 || echo "Git LFS is not installed: get it (https://git-lfs.com) before art is committed, which .gitattributes keeps in it"
if [ -z "$engine" ]; then
    git -C "$path" submodule add "$url" Engine
    commit=$(git -C "$own" rev-parse HEAD)
    if git -C "$path/Engine" cat-file -e "$commit^{commit}" 2> /dev/null; then git -C "$path/Engine" checkout --quiet "$commit"
    else echo "This checkout's commit $commit is not at $url: the game has its default branch"; fi
    git -C "$path" submodule update --init --recursive
    git -C "$path" add Engine
fi
echo "To work on it with a shared engine checkout: Tools/Codex.sh games add $path, then link (Docs/GameLayout.md)"
echo "$path is made. Build it: dotnet build $path/Client/$name.csproj -c Release -p:NuGetAudit=false"
