# Makes the engine's NuGet packages in artifacts/packages (Docs/Packages.md). It publishes them nowhere.
#   Pack.ps1 [-Version x.y.z[-label]] [-DotNet <dotnet>]     without -Version: the one in Tools/Packaging/Packaging.props
param([string]$Version, [string]$DotNet)
$ErrorActionPreference = 'Stop'
$engine = Split-Path -Parent $PSScriptRoot
# (FindDotNet.ps1 also gets the SDK where there is none, on Windows)
if ($env:OS -eq 'Windows_NT') { $DotNet = & (Join-Path $PSScriptRoot 'FindDotNet.ps1') -DotNet $DotNet }
elseif (!$DotNet) { $DotNet = 'dotnet' }
$out = Join-Path $engine 'artifacts/packages'
if (Test-Path -LiteralPath $out) { Get-ChildItem -LiteralPath $out -File | Where-Object { $_.Extension -in '.nupkg', '.snupkg' } | Remove-Item }
$more = @(); if ($Version) { $more += "-p:CodexEngineVersion=$Version" }
& $DotNet pack (Join-Path $engine 'CodexEngine.sln') -c Release -p:NuGetAudit=false -p:CodexPacking=true -p:CodexDevLink=false --nologo -v q @more
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Get-ChildItem -LiteralPath $out -Filter *.nupkg | ForEach-Object { '{0,8:N1} MB  {1}' -f ($_.Length / 1MB), $_.Name }
