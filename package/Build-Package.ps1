<#
.SYNOPSIS
    Builds the release files of uNote: a zip and an MSIX package, both for x64.

.DESCRIPTION
    The version comes from <Version> in src/uNote.csproj.

    - uNote-<version>-win-x64.zip: needs the .NET desktop runtime on the machine.
    - uNote-<version>-x64.msix: carries the .NET runtime with it.

    An MSIX package installs only if it is signed with a certificate the machine trusts.
    Pass -CertificatePath to sign with your own certificate, or -SelfSign to sign with a
    certificate made for this one build; its public part is written next to the package
    as a .cer file, which has to be trusted on a machine before the package installs there.
    Without either, the package is left unsigned.

.EXAMPLE
    ./package/Build-Package.ps1 -SelfSign
#>
[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot '..\artifacts'),

    # A .pfx file to sign the MSIX with. Its password is read from the environment variable
    # MSIX_CERT_PASSWORD, so that it does not show up in a command line.
    [string]$CertificatePath,

    [switch]$SelfSign
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $root 'src\uNote.csproj'
$runtime = 'win-x64'
# The program is in Korean only: the translated resources of .NET for other languages are left out.
$languages = '-p:SatelliteResourceLanguages=ko'

function Invoke-Tool {
    param([string]$Path, [string[]]$Arguments)
    & $Path @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$(Split-Path $Path -Leaf) failed with exit code $LASTEXITCODE."
    }
}

function Find-SdkTool {
    param([string]$Name)
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $tool = Get-ChildItem (Join-Path $kits "10.*\x64\$Name") -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
    if (-not $tool) {
        throw "$Name was not found. The Windows SDK has to be installed."
    }
    $tool.FullName
}

$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw "The <Version> in $project has to look like 1.2.3, but it is '$version'."
}

if (Test-Path $OutputDir) {
    Remove-Item $OutputDir -Recurse -Force
}
$OutputDir = (New-Item $OutputDir -ItemType Directory).FullName
$work = (New-Item (Join-Path $OutputDir 'work') -ItemType Directory).FullName

# --- zip -------------------------------------------------------------------------------------

$zipFiles = Join-Path $work 'zip\uNote'
Invoke-Tool dotnet @('publish', $project, '-c', 'Release', '-r', $runtime, '--self-contained', 'false',
    '-p:DebugType=none', $languages, '-o', $zipFiles, '-nologo', '-v', 'minimal')
$zip = Join-Path $OutputDir "uNote-$version-$runtime.zip"
Compress-Archive -Path $zipFiles -DestinationPath $zip

# --- MSIX ------------------------------------------------------------------------------------

$layout = Join-Path $work 'msix'
Invoke-Tool dotnet @('publish', $project, '-c', 'Release', '-r', $runtime, '--self-contained', 'true',
    '-p:DebugType=none', $languages, '-o', $layout, '-nologo', '-v', 'minimal')
Copy-Item (Join-Path $PSScriptRoot 'Assets') (Join-Path $layout 'Assets') -Recurse

# The certificate comes first: its subject is the publisher that goes into the manifest.
$password = $env:MSIX_CERT_PASSWORD
$publisher = $null
$storeCertificate = $null
if ($CertificatePath) {
    $CertificatePath = (Resolve-Path $CertificatePath).Path
    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($CertificatePath, $password)
    $publisher = $certificate.Subject
    $certificate.Dispose()
}
elseif ($SelfSign) {
    $publisher = 'CN=uNote'
    $storeCertificate = New-SelfSignedCertificate -Type Custom -Subject $publisher -FriendlyName 'uNote package signing' `
        -KeyUsage DigitalSignature -KeyExportPolicy Exportable -CertStoreLocation 'Cert:\CurrentUser\My' `
        -NotAfter (Get-Date).AddYears(3) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    $password = [guid]::NewGuid().ToString('N')
    $CertificatePath = Join-Path $work 'selfsigned.pfx'
    Export-PfxCertificate -Cert $storeCertificate -FilePath $CertificatePath `
        -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
    Export-Certificate -Cert $storeCertificate -FilePath (Join-Path $OutputDir "uNote-$version.cer") | Out-Null
    # The files are enough from here on; nothing is left behind in the certificate store.
    Remove-Item $storeCertificate.PSPath
}

$manifestPath = Join-Path $layout 'AppxManifest.xml'
$manifest = [xml](Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw -Encoding UTF8)
$manifest.Package.Identity.Version = "$version.0"
if ($publisher) {
    $manifest.Package.Identity.Publisher = $publisher
}
$manifest.Save($manifestPath)

# resources.pri is what lets Windows pick the logo image for a size or scale.
$makepri = Find-SdkTool 'makepri.exe'
$priConfig = Join-Path $work 'priconfig.xml'
Invoke-Tool $makepri @('createconfig', '/cf', $priConfig, '/dq', 'ko-KR', '/pv', '10.0.0', '/o')
# By default the images for other scales go into separate .pri files, which only a bundle can use.
$config = [xml](Get-Content $priConfig -Raw)
$config.resources.SelectNodes('packaging') | ForEach-Object { [void]$_.ParentNode.RemoveChild($_) }
$config.Save($priConfig)
Invoke-Tool $makepri @('new', '/pr', $layout, '/cf', $priConfig, '/mn', $manifestPath,
    '/of', (Join-Path $layout 'resources.pri'), '/o')

$msix = Join-Path $OutputDir "uNote-$version-x64.msix"
Invoke-Tool (Find-SdkTool 'makeappx.exe') @('pack', '/d', $layout, '/p', $msix, '/o')

if ($CertificatePath) {
    $arguments = @('sign', '/fd', 'SHA256', '/f', $CertificatePath)
    if ($password) {
        $arguments += @('/p', $password)
    }
    if (-not $SelfSign) {
        # A timestamp keeps the signature valid after the certificate expires.
        $arguments += @('/tr', 'http://timestamp.digicert.com', '/td', 'SHA256')
    }
    Invoke-Tool (Find-SdkTool 'signtool.exe') ($arguments + $msix)
}
else {
    Write-Warning 'The MSIX package is not signed, so it will not install as it is.'
}

Remove-Item $work -Recurse -Force
Get-ChildItem $OutputDir | Select-Object Name, Length
