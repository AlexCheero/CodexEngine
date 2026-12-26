# Opens a game's prefabs in the native editor (Editor/, Docs/Editor.md), building what it needs first.
#   EditProject.ps1 -Project <folder with codex.project.json> [-DotNet <dotnet.exe>] [-NoOpen] [-Publish <folder>] [editor arguments...]
# The game's component assembly (codex.project.json: Build) is built into <project>/.codex/game, the editor into
# <project>/.codex/editor (the game with the link to the editor in it, Docs/PlayInEditor.md), so neither touches the game's own builds. -NoOpen only builds.
# The project with extensions of the editor (codex.project.json: BuildEditor), if there is one, goes into <project>/.codex/extensions.
# With no -DotNet it takes the .NET 10 SDK on PATH, or downloads one into the engine's .tools (FindDotNet.ps1).
# -Publish puts a self-contained editor into that folder (under the project; what is there is replaced) and opens nothing:
# its CodexEditor.exe finds the project above it. Run it again after the game's components or the editor change.
# A launcher of any later or earlier engine calls this one (Docs/Editor.md, "The launcher"): -Project, -NoOpen, an exit code other than 0 for a
# failure, and <project>/.codex/editor/CodexEditor.exe with its --project have to stay as they are.
param(
    [Parameter(Mandatory)][string]$Project,
    [string]$DotNet,
    [switch]$NoOpen,
    [string]$Publish,
    [Parameter(ValueFromRemainingArguments)][string[]]$EditorArguments
)
$ErrorActionPreference = 'Stop'
$engine = Split-Path -Parent $PSScriptRoot
$Project = (Resolve-Path -LiteralPath $Project).Path.TrimEnd('\')
$DotNet = & (Join-Path $PSScriptRoot 'FindDotNet.ps1') -DotNet $DotNet
# (its comments are taken out: Windows PowerShell does not read them)
$settings = (@(Get-Content -LiteralPath (Join-Path $Project 'codex.project.json')) -notmatch '^\s*//') -join "`n" | ConvertFrom-Json

function Build([string]$file, [string]$name, [string[]]$more = @()) {
    $out = (Join-Path $Project ".codex/$name/").Replace('\', '/')
    & $DotNet build $file -c Release -p:NuGetAudit=false "-p:OutDir=$out" @more --nologo -v q -clp:ErrorsOnly
    if ($LASTEXITCODE -ne 0) { Write-Host "`n$file did not build. If the editor is open, close it first."; exit $LASTEXITCODE }
}
if ($settings.Build) { Build (Join-Path $Project $settings.Build) 'game' @('-p:CodexDevLink=true') }
if ($settings.BuildEditor) { Build (Join-Path $Project $settings.BuildEditor) 'extensions' @('-p:CodexDevLink=true') }
if ($Publish) {
    $out = [IO.Path]::GetFullPath((Join-Path $Project $Publish))
    if (-not $out.StartsWith("$Project\", [StringComparison]::OrdinalIgnoreCase)) { throw "-Publish names a folder under $Project" }
    if (Test-Path -LiteralPath $out) {
        # (only a folder this made is replaced)
        if (-not (Test-Path -LiteralPath (Join-Path $out 'CodexEditor.exe'))) { throw "$out is there and holds no editor" }
        Remove-Item -LiteralPath $out -Recurse -Force
    }
    & $DotNet publish (Join-Path $engine 'Editor/CodexEngine.Editor.csproj') -c Release -o $out -p:NuGetAudit=false --nologo -v q
    if ($LASTEXITCODE -ne 0) { Write-Host "`nThe editor did not publish."; exit $LASTEXITCODE }
    Write-Host "$out\CodexEditor.exe"
    exit 0
}
Build (Join-Path $engine 'Editor/CodexEngine.Editor.csproj') 'editor'
if ($NoOpen) { exit 0 }
$arguments = @('--project', "`"$Project`"") + @($EditorArguments | Where-Object { $_ } | ForEach-Object { "`"$_`"" })
Start-Process -FilePath (Join-Path $Project '.codex/editor/CodexEditor.exe') -ArgumentList $arguments -WorkingDirectory $Project
