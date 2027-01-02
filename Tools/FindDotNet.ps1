# Returns the path of a dotnet.exe with a .NET 10 (or later) SDK, ready to build the engine:
#   the one named by -DotNet, else the one on PATH or in Program Files, else the pinned SDK, downloaded once for all engines and games of this
#   user into %LOCALAPPDATA%/CodexEngine/tools (one in <engine>/.tools, where it used to go, is taken too).
# The editor calls this as well, from a folder of its own (Export/DotNetSdk.cs, which looks in the same places).
# DOTNET_ROOT is set to its folder for this process, so programs built with it start on a PC with no .NET installed.
param([string]$DotNet)
$ErrorActionPreference = 'Stop'

function SdkRoot([string]$command) {
    if (!(Get-Command $command -CommandType Application -ErrorAction SilentlyContinue)) { return }
    foreach ($line in & $command --list-sdks) {
        # "10.0.404 [C:\Program Files\dotnet\sdk]"
        if ($line -match '^(\d+)\.\S+ \[(.+)\]$' -and [int]$Matches[1] -ge 10) { return Split-Path $Matches[2] }
    }
}

if ($DotNet -eq 'dotnet') { $DotNet = '' } # (what a launcher passes when it found none itself)
$root = SdkRoot $(if ($DotNet) { $DotNet } else { 'dotnet' })
if ($DotNet -and !$root) { throw "'$DotNet' has no .NET 10 SDK" }
# (just installed, it is not on the PATH of what was already running)
if (!$root -and $env:ProgramFiles) { $root = SdkRoot (Join-Path $env:ProgramFiles 'dotnet/dotnet.exe') }
if (!$root) {
    $tools = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools'
    if (!(Test-Path -LiteralPath (Join-Path $tools 'sdk/dotnet.exe')) -and $env:LOCALAPPDATA) { $tools = Join-Path $env:LOCALAPPDATA 'CodexEngine/tools' }
    return (& (Join-Path $PSScriptRoot 'InitializeToolchain.ps1') -ToolDirectory $tools -RuntimeOnly).DotNet
}
& (Join-Path $PSScriptRoot 'EnsureVcRuntime.ps1')
$env:DOTNET_ROOT = $root
$env:DOTNET_ROOT_X64 = $root
Join-Path $root 'dotnet.exe'
