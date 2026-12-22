# The native libraries of the packages (Slang, Jolt, SDL, VMA) need the Visual C++ runtime, which a new Windows does not
# have. Installs Microsoft's redistributable when it is missing (Windows asks for permission); does nothing otherwise.
$ErrorActionPreference = 'Stop'
$missing = @('msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll' |
    Where-Object { !(Test-Path -LiteralPath (Join-Path ([Environment]::SystemDirectory) $_)) })
if ($missing.Count -eq 0) { return }
$url = 'https://aka.ms/vs/17/release/vc_redist.x64.exe'
$installer = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName() + '.exe')
try {
    Write-Host 'Installing the Visual C++ runtime (Windows will ask for permission)...'
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -UseBasicParsing $url -OutFile $installer
    # (the link always gives the newest release, so its signature is checked rather than a pinned hash)
    $signature = Get-AuthenticodeSignature -LiteralPath $installer
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "$url is not signed by Microsoft"
    }
    $setup = Start-Process -FilePath $installer -ArgumentList '/install', '/passive', '/norestart' -Verb RunAs -PassThru -Wait
    if ($setup.ExitCode -notin 0, 1638, 3010) { throw "The Visual C++ runtime did not install (code $($setup.ExitCode)). Install it from $url" }
} finally { if (Test-Path -LiteralPath $installer) { Remove-Item -LiteralPath $installer } }
