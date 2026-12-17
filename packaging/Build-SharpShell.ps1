# Rebuilds SharpMenu.dll (optional) and builds/signs the sparse package used by
# Sharp's Windows 11 main context menu. Requires the Windows SDK (makeappx and
# signtool) when a signed package is wanted. The package is identity-only: the
# app, the native command DLL and assets are loaded from Sharp.exe's directory.
[CmdletBinding()]
param(
    [switch]$RebuildNative,
    [switch]$NoSign,
    [switch]$TrustCertificate,
    [string]$CertificateSubject = "CN=Sharp"
)

$ErrorActionPreference = "Stop"
$packaging = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $packaging
$nativeSource = Join-Path $repo "native\SharpMenu.cpp"
$nativeDef = Join-Path $repo "native\SharpMenu.def"
$nativeDll = Join-Path $packaging "SharpMenu.dll"
$manifestSource = Join-Path $packaging "AppxManifest.xml"
$msixName = "Sharp.Sparse.msix"
if ($NoSign) { $msixName = "Sharp.Sparse.unsigned.msix" }
$msixPath = Join-Path $packaging $msixName

if ($RebuildNative -or -not (Test-Path -LiteralPath $nativeDll)) {
    $cl = Get-Command cl.exe -ErrorAction SilentlyContinue
    if (-not $cl) {
        throw "cl.exe was not found. Run this from a Visual Studio x64 Native Tools Command Prompt, or keep the prebuilt packaging\SharpMenu.dll."
    }
    $work = Join-Path ([IO.Path]::GetTempPath()) ("sharp-shell-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        Push-Location $work
        & $cl.Source /nologo /LD /O2 /EHsc /DUNICODE /D_UNICODE "/Fe:$nativeDll" $nativeSource /link "/DEF:$nativeDef" ole32.lib uuid.lib advapi32.lib kernel32.lib
        if ($LASTEXITCODE -ne 0) { throw "Compiling SharpMenu.dll failed." }
    } finally {
        Pop-Location
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not (Test-Path -LiteralPath $nativeDll)) { throw "SharpMenu.dll is missing." }

function Find-SdkTool([string]$name) {
    $command = Get-Command $name -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    $kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kits) {
        $candidate = Get-ChildItem -LiteralPath $kits -Recurse -Filter $name -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "\\x64\\" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($candidate) { return $candidate.FullName }
    }
    return $null
}

$makeappx = Find-SdkTool "makeappx.exe"
if (-not $makeappx) { throw "makeappx.exe was not found. Install the Windows SDK or use Developer Mode with the loose manifest." }

$stage = Join-Path ([IO.Path]::GetTempPath()) ("sharp-package-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path (Join-Path $stage "Assets") -Force | Out-Null
try {
    Copy-Item -LiteralPath $manifestSource -Destination (Join-Path $stage "AppxManifest.xml")
    Copy-Item -Path (Join-Path $packaging "Assets\*") -Destination (Join-Path $stage "Assets") -Recurse
    & $makeappx pack /o /h SHA256 /d $stage /p $msixPath /nv
    if ($LASTEXITCODE -ne 0) { throw "makeappx could not create Sharp.Sparse.msix." }
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $NoSign) {
    if ($CertificateSubject -ne "CN=Sharp") {
        throw "Keep the publisher CN=Sharp so Sharp.exe's embedded msix identity and AppxManifest.xml stay in sync."
    }
    $signtool = Find-SdkTool "signtool.exe"
    if (-not $signtool) { throw "signtool.exe was not found. Install the Windows SDK or build with -NoSign." }
    $certificate = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Subject -eq $CertificateSubject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
        Sort-Object NotAfter -Descending |
        Select-Object -First 1
    if (-not $certificate) {
        $certificate = New-SelfSignedCertificate -Type Custom -Subject $CertificateSubject `
            -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -CertStoreLocation Cert:\CurrentUser\My `
            -KeyUsage DigitalSignature -FriendlyName "Sharp local package signing" `
            -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
    }
     & $signtool sign /fd SHA256 /sha1 $certificate.Thumbprint /tr http://timestamp.digicert.com /td SHA256 $msixPath
    if ($LASTEXITCODE -ne 0) { throw "Signing Sharp.Sparse.msix failed." }
    $cerPath = Join-Path $packaging "Sharp.Sparse.cer"
    Export-Certificate -Cert $certificate -FilePath $cerPath -Force | Out-Null
    if ($TrustCertificate) {
        Import-Certificate -FilePath $cerPath -CertStoreLocation Cert:\CurrentUser\TrustedPeople | Out-Null
    }
    Write-Host "Built $msixPath"
    Write-Host "Publisher certificate: $cerPath (thumbprint $($certificate.Thumbprint))"
    if (-not $TrustCertificate) {
        Write-Host "Trust it for this user, then turn Open with Sharp off and on again:"
        Write-Host "  Import-Certificate -FilePath '$cerPath' -CertStoreLocation Cert:\CurrentUser\TrustedPeople"
    } else {
        Write-Host "Certificate trusted for the current user. Turn Open with Sharp off and on again to register the signed package."
    }
} else {
    Write-Host "Built unsigned $msixPath. Sign it before Add-AppxPackage will accept it outside Developer Mode."
}
