#!/usr/bin/env bash
# The games of this PC and their engine: codex games, link, check, update ... (Docs/GameLayout.md). Needs git and a .NET 10 SDK.
exec dotnet run --project "$(dirname "${BASH_SOURCE[0]}")/Codex/CodexEngine.CodexTool.csproj" -c Release -p:NuGetAudit=false -v q -- "$@"
