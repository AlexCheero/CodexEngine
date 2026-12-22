# Returns the path of a dotnet.exe with a .NET 10 (or later) SDK, ready to build the engine:
#   the one named by -DotNet, else the one on PATH, else the pinned SDK, downloaded into <engine>/.tools.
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
if (!$root) {
    $tools = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools'
    return (& (Join-Path $PSScriptRoot 'InitializeToolchain.ps1') -ToolDirectory $tools -RuntimeOnly).DotNet
}
& (Join-Path $PSScriptRoot 'EnsureVcRuntime.ps1')
$env:DOTNET_ROOT = $root
$env:DOTNET_ROOT_X64 = $root
Join-Path $root 'dotnet.exe'
