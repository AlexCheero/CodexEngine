# Opens a Gum project in the Gum tool (UI layout editor), fetching the pinned release into a tool folder first.
#   EditUi.ps1 -Project <file.gumx> -ToolDirectory <dir> [-NoOpen]
# -NoOpen only makes sure the tool is there and prints where Gum.exe and gumcli.exe are.
# Gum.exe is self-contained; gumcli is not: run it with DOTNET_ROOT pointing at a .NET 10 runtime or SDK
# (InitializeToolchain.ps1 puts one in <ToolDirectory>/sdk).
# The pin (release tag, asset, SHA256) changes on its own, never inside other work.
param(
    [string]$Project,
    [Parameter(Mandatory)][string]$ToolDirectory,
    [switch]$NoOpen
)
$ErrorActionPreference = 'Stop'
$release = 'Release_November_02_2026'
$url = "https://github.com/vchelaru/Gum/releases/download/$release/Gum-win-x64.zip"
$sha256 = '2FFBC11FC9F4302ED31FE9B42E2C6451D1AA4EA80CB25AD019B524B83CF7DA3E'
$gumDir = Join-Path $ToolDirectory "gum/$release"
$gum = Join-Path $gumDir 'Gum.exe'
$cli = Join-Path $gumDir 'GumCli/gumcli.exe'
if (!(Test-Path -LiteralPath $gum)) {
    New-Item -Force -ItemType Directory -Path $gumDir | Out-Null
    # A copy of the archive already in the tool folder (a run that stopped after the download) is used when it checks out.
    $archive = Join-Path $ToolDirectory 'gum/Gum-win-x64.zip'
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $sha256) {
        Write-Host "Downloading the Gum tool ($release, about 190 MB)..."
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -UseBasicParsing $url -OutFile $archive
    }
    try {
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $sha256) { throw "Checksum mismatch for $url" }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $gumDir)
    } catch {
        Remove-Item -Recurse -Force -LiteralPath $gumDir -ErrorAction SilentlyContinue
        throw
    } finally { if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive } }
}
if ($NoOpen) { [pscustomobject]@{ Gum = $gum; GumCli = $cli }; exit 0 }
if (!$Project) { throw 'EditUi.ps1: -Project names the .gumx file to open' }
$Project = (Resolve-Path -LiteralPath $Project).Path
Start-Process -FilePath $gum -ArgumentList "`"$Project`"" -WorkingDirectory $gumDir
