# Makes a new game from Templates/CodexGame, with this engine as a submodule. Installs nothing.
#   NewGame.ps1 -Name <Name> [-Path <folder>] [-EngineUrl <git url>] [-Engine <folder>] [-DotNet <dotnet.exe>]
# The name: letters and digits, a letter first; it becomes the program, the projects and the namespace.
# -Path       the game's folder, new or empty (else .\<Name>)
# -EngineUrl  where the submodule comes from (else this checkout's origin). It is set to this checkout's commit where the url has that.
# -Engine     uses an engine checkout that is there already, by its place from the game, in place of a submodule: for trying things out
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9]*$')][string]$Name,
    [string]$Path = $Name,
    [string]$EngineUrl,
    [string]$Engine,
    [string]$DotNet
)
$ErrorActionPreference = 'Stop'
$own = Split-Path -Parent $PSScriptRoot
$Path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
if ((Test-Path -LiteralPath $Path) -and (Get-ChildItem -LiteralPath $Path -Force | Select-Object -First 1)) { throw "$Path is there and not empty" }
if (-not $Engine -and -not $EngineUrl) {
    $EngineUrl = & git -C $own remote get-url origin
    if ($LASTEXITCODE -ne 0 -or -not $EngineUrl) { throw 'This checkout has no origin: say where the submodule comes from with -EngineUrl, or name a checkout with -Engine' }
}
$place = 'Engine/'
if ($Engine) {
    $there = (Resolve-Path -LiteralPath $Engine).Path.TrimEnd('\', '/')
    if (-not (Test-Path -LiteralPath (Join-Path $there 'CodexEngine.sln'))) { throw "$there is no engine checkout" }
    $from = [Uri]($Path.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar)
    $place = [Uri]::UnescapeDataString($from.MakeRelativeUri([Uri]($there + [IO.Path]::DirectorySeparatorChar)).ToString())
    if ($place -match '^file:') { throw 'The engine and the game have to be on one drive' }
}
$DotNet = & (Join-Path $PSScriptRoot 'FindDotNet.ps1') -DotNet $DotNet

# (a folder for the template engine's own files, so that nothing stays installed for this user)
$hive = Join-Path ([IO.Path]::GetTempPath()) ('codex-new-' + [Guid]::NewGuid().ToString('N'))
try {
    & $DotNet new install (Join-Path $own 'Templates/CodexGame') --debug:custom-hive $hive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The template did not load' }
    & $DotNet new codex-game --name $Name --output $Path --engine $place --debug:custom-hive $hive
    if ($LASTEXITCODE -ne 0) { throw 'The game was not made' }
} finally { if (Test-Path -LiteralPath $hive) { Remove-Item -LiteralPath $hive -Recurse -Force } }

& git -C $Path init --quiet
if ($LASTEXITCODE -ne 0) { throw 'git init failed' }
$ErrorActionPreference = 'Continue'
& git -C $Path lfs install --local 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host 'Git LFS is not installed: get it (https://git-lfs.com) before art is committed, which .gitattributes keeps in it' }
$ErrorActionPreference = 'Stop'
if (-not $Engine) {
    & git -C $Path submodule add $EngineUrl Engine
    if ($LASTEXITCODE -ne 0) { throw "The engine did not come from $EngineUrl" }
    $commit = & git -C $own rev-parse HEAD
    # (Windows PowerShell takes a program's error text for an error of the script's while it is Stop)
    $ErrorActionPreference = 'Continue'
    & git -C (Join-Path $Path 'Engine') cat-file -e "$commit^{commit}" 2>$null
    $has = $LASTEXITCODE -eq 0
    $ErrorActionPreference = 'Stop'
    if ($has) { & git -C (Join-Path $Path 'Engine') checkout --quiet $commit }
    else { Write-Host "This checkout's commit $commit is not at ${EngineUrl}: the game has its default branch" }
    & git -C $Path submodule update --init --recursive
    if ($LASTEXITCODE -ne 0) { throw 'The submodules did not come' }
    & git -C $Path add Engine
}
Write-Host "To work on it with a shared engine checkout: codex games add `"$Path`", then codex link (Docs/GameLayout.md)"
Write-Host "$Path is made. Next: cd there, ./Run.ps1 to play, ./Edit.ps1 for the editor, and git commit."
exit 0
