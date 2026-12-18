# Opens a game's prefabs in the native editor (Editor/, Docs/Editor.md), building what it needs first.
#   EditProject.ps1 -Project <folder with codex.project.json> [-DotNet <dotnet.exe>] [-NoOpen] [editor arguments...]
# The game's component assembly (codex.project.json: Build) is built into <project>/.codex/game, the editor into
# <project>/.codex/editor, so neither touches the game's own builds. -NoOpen only builds.
param(
    [Parameter(Mandatory)][string]$Project,
    [string]$DotNet = 'dotnet',
    [switch]$NoOpen,
    [Parameter(ValueFromRemainingArguments)][string[]]$EditorArguments
)
$ErrorActionPreference = 'Stop'
$engine = Split-Path -Parent $PSScriptRoot
$Project = (Resolve-Path -LiteralPath $Project).Path.TrimEnd('\')
# (its comments are taken out: Windows PowerShell does not read them)
$settings = ((Get-Content -LiteralPath (Join-Path $Project 'codex.project.json')) -notmatch '^\s*//') -join "`n" | ConvertFrom-Json

function Build([string]$file, [string]$name) {
    $out = (Join-Path $Project ".codex/$name/").Replace('\', '/')
    & $DotNet build $file -c Release -p:NuGetAudit=false "-p:OutDir=$out" --nologo -v q -clp:ErrorsOnly
    if ($LASTEXITCODE -ne 0) { Write-Host "`n$file did not build. If the editor is open, close it first."; exit $LASTEXITCODE }
}
if ($settings.Build) { Build (Join-Path $Project $settings.Build) 'game' }
Build (Join-Path $engine 'Editor/CodexEngine.Editor.csproj') 'editor'
if ($NoOpen) { exit 0 }
$arguments = @('--project', "`"$Project`"") + @($EditorArguments | Where-Object { $_ } | ForEach-Object { "`"$_`"" })
Start-Process -FilePath (Join-Path $Project '.codex/editor/CodexEditor.exe') -ArgumentList $arguments -WorkingDirectory $Project
