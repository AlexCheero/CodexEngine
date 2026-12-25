# Gives the folder of the engine this game is built with: the checkout codex.local.props names ("codex link"), else the submodule.
# The other scripts ask here, so that they and the build use the same one.
$ErrorActionPreference = 'Stop'
$local = Join-Path $PSScriptRoot 'codex.local.props'
$root = Join-Path $PSScriptRoot '@ENGINE@'
if (Test-Path -LiteralPath $local) {
    $file = New-Object System.Xml.XmlDocument
    $file.Load($local)
    $named = $file.SelectSingleNode('//CodexEngineRoot')
    if ($named) { $root = [Uri]::UnescapeDataString($named.InnerText) }
}
if (-not (Test-Path -LiteralPath (Join-Path $root 'CodexEngine.sln'))) { throw "There is no engine in ${root}: git submodule update --init --recursive, or codex link" }
$root
