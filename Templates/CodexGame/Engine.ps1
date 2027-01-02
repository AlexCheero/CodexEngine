# Gives the folder of the engine this game is built with: the checkout codex.local.props names ("codex link"), else the submodule.
# The other scripts ask here, so that they and the build use the same one.
$ErrorActionPreference = 'Stop'
$named = $null
$local = Join-Path $PSScriptRoot 'codex.local.props'
$root = Join-Path $PSScriptRoot '@ENGINE@'
if (Test-Path -LiteralPath $local) {
    $file = New-Object System.Xml.XmlDocument
    $file.Load($local)
    $named = $file.SelectSingleNode('//CodexEngineRoot')
    if ($named) { $root = [Uri]::UnescapeDataString($named.InnerText) }
}
function Test-Engine { Test-Path -LiteralPath (Join-Path $root 'CodexEngine.sln') }
# (cloned without its submodule)
if (-not (Test-Engine) -and -not $named -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot '.gitmodules'))) {
    Write-Host 'Getting the engine. The first time takes some minutes...'
    & git -C $PSScriptRoot submodule update --init --recursive | Out-Host
}
if (-not (Test-Engine)) { throw "There is no engine in ${root}: git submodule update --init --recursive, or codex link" }
$root
