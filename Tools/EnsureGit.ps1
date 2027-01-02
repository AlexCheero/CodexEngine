# Git with Git LFS, which get a game and send an artist's work. Installs Git for Windows when one of them is missing (Windows asks for
# permission); does nothing otherwise. Called by CodexHub and Tools/GetEngine.ps1.
$ErrorActionPreference = 'Stop'
function Find-Git {
    $places = @(Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1 | ForEach-Object { $_.Source })
    # (just installed, it is not on the PATH of what was already running)
    $places += @($env:ProgramFiles, $(if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'Programs' })) | Where-Object { $_ } | ForEach-Object { Join-Path $_ 'Git/cmd/git.exe' }
    foreach ($git in $places) {
        if (!(Test-Path -LiteralPath $git)) { continue }
        # (Windows PowerShell takes a program's error text for an error of the script's while it is Stop)
        $ErrorActionPreference = 'Continue'
        & $git lfs version 2>$null | Out-Null
        $works = $LASTEXITCODE -eq 0
        $ErrorActionPreference = 'Stop'
        if ($works) { return $git }
    }
}
$found = Find-Git
if (!$found) {
    $url = 'https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/Git-2.56.1.2-64-bit.exe'
    $digest = '4666c08263a3d9e2b2631cc27a4b4b4fac67ce9815470b8fe10219dc09bd8b1f'
    $installer = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName() + '.exe')
    try {
        Write-Host 'Downloading Git...'
        $ProgressPreference = 'SilentlyContinue' # Windows PowerShell's progress bar slows a download many times over
        Invoke-WebRequest -UseBasicParsing $url -OutFile $installer
        if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash -ne $digest) { throw "Checksum mismatch for $url" }
        Write-Host 'Installing Git (Windows will ask for permission)...'
        $setup = Start-Process -FilePath $installer -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-' -Verb RunAs -PassThru -Wait
        if ($setup.ExitCode -ne 0) { throw "Git did not install (code $($setup.ExitCode)). Install it from https://git-scm.com/download/win" }
    } finally { if (Test-Path -LiteralPath $installer) { Remove-Item -LiteralPath $installer } }
    $found = Find-Git
    if (!$found) { throw 'Git was installed but is not found: start this again, or install it from https://git-scm.com/download/win' }
}
# For the script that called this one.
$env:PATH = (Split-Path $found) + ';' + $env:PATH
