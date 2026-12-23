<#
.SYNOPSIS
    Builds, optionally code-signs, packages and hashes a LaptopedWM release.

.DESCRIPTION
    Release pipeline for LaptopedWM:

      1. Resolves the release version (parameter or <Version> in LaptopedWM.csproj).
      2. Publishes LaptopedWM.csproj (Release, win-x64, self-contained, single-file) to dist\publish
         and copies LaptopedWM.exe to dist\LaptopedWM.exe (the auto-updater asset).
      3. Signs dist\LaptopedWM.exe with Authenticode when a signing certificate is configured.
      4. Optionally creates dist\LaptopedWM-v<Version>-win-x64.zip containing only LaptopedWM.exe
         (the signed one).
      5. Optionally builds dist\LaptopedWMSetup.exe with Inno Setup (ISCC.exe) and signs it.
      6. Writes dist\SHA256SUMS.txt ("<sha256>  <filename>", UTF-8 without BOM, CRLF) containing
         LaptopedWM.exe, the zip (unless -NoZip) and LaptopedWMSetup.exe (if built this run).

    Signing never uses a self-signed certificate. A real OV/EV code-signing certificate
    (PFX or installed certificate) or Azure Trusted Signing is required to build SmartScreen
    reputation; self-signed certificates do NOT remove SmartScreen warnings.

    The PFX password is read ONLY from the SIGN_PFX_PASSWORD environment variable and is never
    accepted as a parameter, logged or printed.

.PARAMETER Version
    Release version, e.g. 1.6.0. Defaults to the <Version> element in LaptopedWM.csproj.

.PARAMETER SkipBuild
    Reuse the existing dist\publish\LaptopedWM.exe instead of running dotnet publish.

.PARAMETER SkipInstaller
    Do not build dist\LaptopedWMSetup.exe with Inno Setup.

.PARAMETER RequireSignature
    Fail before publishing if no signing certificate is configured.

.PARAMETER PfxPath
    Path to a .pfx code-signing certificate. Defaults to $env:SIGN_PFX_PATH.
    Requires $env:SIGN_PFX_PASSWORD. The certificate is imported temporarily into
    Cert:\CurrentUser\My for signing and removed again afterwards.

.PARAMETER CertificateThumbprint
    SHA-1 thumbprint of an already-installed code-signing certificate in
    Cert:\CurrentUser\My or Cert:\LocalMachine\My. Defaults to $env:SIGN_CERT_THUMBPRINT.

.PARAMETER TimestampUrl
    RFC 3161 / Authenticode timestamp server. Defaults to http://timestamp.digicert.com.
    Pass '' to sign without a timestamp (not recommended for releases).

.PARAMETER NoZip
    Do not create dist\LaptopedWM-v<Version>-win-x64.zip.

.EXAMPLE
    # Unsigned local release build (prints a prominent warning)
    .\scripts\release.ps1

.EXAMPLE
    # Release build signed with a PFX (password from environment)
    $env:SIGN_PFX_PATH = 'C:\certs\laptoped-codesign.pfx'
    $env:SIGN_PFX_PASSWORD = '<from your secret store>'
    .\scripts\release.ps1 -Version 1.6.0 -RequireSignature

.EXAMPLE
    # Sign with an installed certificate by thumbprint, skip the Inno Setup installer
    $env:SIGN_CERT_THUMBPRINT = '0123456789ABCDEF0123456789ABCDEF01234567'
    .\scripts\release.ps1 -SkipInstaller -RequireSignature

.EXAMPLE
    # Re-package and re-hash an existing publish output without rebuilding
    .\scripts\release.ps1 -Version 1.6.0 -SkipBuild
#>
#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Version = '',
    [switch]$SkipBuild,
    [switch]$SkipInstaller,
    [switch]$RequireSignature,
    [string]$PfxPath = $env:SIGN_PFX_PATH,
    [string]$CertificateThumbprint = $env:SIGN_CERT_THUMBPRINT,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [switch]$NoZip
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# Native tools (dotnet, ISCC) report failures through exit codes; we check $LASTEXITCODE ourselves.
if (Test-Path Variable:PSNativeCommandUseErrorActionPreference) {
    $PSNativeCommandUseErrorActionPreference = $false
}

# ---------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------

function Write-Section {
    param([string]$Title)
    Write-Host ""
    Write-Host "==> $Title" -ForegroundColor Cyan
}

function Write-Ok {
    param([string]$Message)
    Write-Host "  OK: $Message" -ForegroundColor Green
}

function Write-UnsignedWarning {
    Write-Host ""
    Write-Host "************************************************************************" -ForegroundColor Yellow
    Write-Host " WARNING: NO SIGNING CERTIFICATE CONFIGURED - ARTIFACTS WILL BE UNSIGNED" -ForegroundColor Yellow
    Write-Host " SmartScreen warnings will remain for users who download these files." -ForegroundColor Yellow
    Write-Host " Removing SmartScreen warnings requires a trusted code-signing identity:" -ForegroundColor Yellow
    Write-Host "   - an OV or EV code-signing certificate (PFX), or an EV certificate on a" -ForegroundColor Yellow
    Write-Host "     hardware token / HSM, or" -ForegroundColor Yellow
    Write-Host "   - Azure Trusted Signing (Microsoft's managed signing service)." -ForegroundColor Yellow
    Write-Host " Reputation builds up over time with a trusted certificate; self-signed" -ForegroundColor Yellow
    Write-Host " certificates do NOT remove SmartScreen warnings and are never used here." -ForegroundColor Yellow
    Write-Host " Configure SIGN_PFX_PATH + SIGN_PFX_PASSWORD or SIGN_CERT_THUMBPRINT." -ForegroundColor Yellow
    Write-Host "************************************************************************" -ForegroundColor Yellow
    Write-Host ""
}

function Get-CsprojVersion {
    param([Parameter(Mandatory = $true)][string]$Path)
    [xml]$doc = Get-Content -Raw -LiteralPath $Path
    foreach ($xpath in @('//PropertyGroup/Version', '//PropertyGroup/VersionPrefix')) {
        $nodes = @($doc.SelectNodes($xpath))
        foreach ($node in $nodes) {
            if ($node -and $node.InnerText -and $node.InnerText.Trim()) {
                return $node.InnerText.Trim()
            }
        }
    }
    return $null
}

function Resolve-DotNet {
    $bundled = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    $candidates = New-Object System.Collections.Generic.List[string]
    if (Test-Path -LiteralPath $bundled -PathType Leaf) { $candidates.Add($bundled) }
    $cmd = Get-Command 'dotnet' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd -and $cmd.Source -and -not $candidates.Contains($cmd.Source)) { $candidates.Add($cmd.Source) }

    foreach ($exe in $candidates) {
        try {
            $output = @(& $exe --list-sdks 2>$null)
            if ($LASTEXITCODE -eq 0 -and $output) {
                $sdks = @($output | Where-Object { $_ -match '^9\.' })
                if ($sdks.Count -gt 0) {
                    return [pscustomobject]@{ Path = $exe; Sdks = $sdks }
                }
            }
        } catch {
            continue
        }
    }

    $checked = if ($candidates.Count -gt 0) { $candidates -join ', ' } else { '(no dotnet.exe found on PATH or in ~\.dotnet)' }
    throw "No .NET 9 SDK found. Checked: $checked. Install the .NET 9 SDK (preferred: $bundled) or add a dotnet with a 9.x SDK to PATH, then retry."
}

function Find-Iscc {
    $cmd = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd -and $cmd.Source) { return $cmd.Source }
    $dirs = New-Object System.Collections.Generic.List[string]
    if (${env:ProgramFiles(x86)}) { $dirs.Add((Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6')) }
    if ($env:ProgramFiles) { $dirs.Add((Join-Path $env:ProgramFiles 'Inno Setup 6')) }
    if ($env:LOCALAPPDATA) { $dirs.Add((Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6')) }
    foreach ($d in $dirs) {
        $exe = Join-Path $d 'ISCC.exe'
        if (Test-Path -LiteralPath $exe -PathType Leaf) { return $exe }
    }
    return $null
}

function Test-CodeSigningEku {
    param([Parameter(Mandatory = $true)][System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    foreach ($ext in $Certificate.Extensions) {
        if ($ext -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]) {
            foreach ($oid in $ext.EnhancedKeyUsages) {
                if ($oid.Value -eq '1.3.6.1.5.5.7.3.3') { return $true }
            }
        }
    }
    return $false
}

function Get-CertFromStore {
    param(
        [Parameter(Mandatory = $true)][string]$Thumbprint,
        [Parameter(Mandatory = $true)][string[]]$Stores
    )
    foreach ($store in $Stores) {
        $found = @(Get-ChildItem -Path $store -ErrorAction SilentlyContinue | Where-Object { $_.Thumbprint -eq $Thumbprint })
        if ($found.Count -gt 0) {
            $withKey = $found | Where-Object { $_.HasPrivateKey } | Select-Object -First 1
            if (-not $withKey) {
                throw "Certificate $Thumbprint exists in $store but has no accessible private key. Run the script as the user who owns the private key (or as administrator for LocalMachine\My)."
            }
            return [pscustomobject]@{ Certificate = $withKey; Store = $store }
        }
    }
    return $null
}

function Import-ReleaseCertificate {
    <#
        Resolves the signing certificate from a PFX. The PFX is first opened with an
        ephemeral key (no store persistence) to identify its code-signing certificate.
        If that certificate is not already in CurrentUser\My, it is imported there with
        Import-PfxCertificate for the duration of the signing and the exact thumbprints
        added by this run are returned for cleanup in the caller's finally block.
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Password
    )
    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
    $collection = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2Collection
    try {
        $collection.Import($Path, $Password, $flags)
    } catch {
        throw "Could not open PFX '$Path' with the password from SIGN_PFX_PASSWORD: $($_.Exception.Message)"
    }
    $withKey = @($collection | Where-Object { $_.HasPrivateKey })
    if ($withKey.Count -eq 0) {
        throw "PFX '$Path' contains no certificate with a private key."
    }
    $ekuMatches = @($withKey | Where-Object { Test-CodeSigningEku -Certificate $_ })
    $probe = if ($ekuMatches.Count -gt 0) { $ekuMatches[0] } else { $withKey[0] }
    $thumb = $probe.Thumbprint.ToUpperInvariant()
    foreach ($c in $collection) { try { $c.Dispose() } catch { } }

    $existing = Get-CertFromStore -Thumbprint $thumb -Stores @('Cert:\CurrentUser\My')
    if ($existing) {
        return [pscustomobject]@{
            Certificate         = $existing.Certificate
            ImportedThumbprints = @()
            Source              = "existing CurrentUser\My certificate $thumb (matches PFX)"
        }
    }

    $before = @{}
    foreach ($c in @(Get-ChildItem -Path 'Cert:\CurrentUser\My' -ErrorAction SilentlyContinue)) {
        $before[$c.Thumbprint] = $true
    }
    $secure = ConvertTo-SecureString -String $Password -AsPlainText -Force
    try {
        $imported = Import-PfxCertificate -FilePath $Path -CertStoreLocation 'Cert:\CurrentUser\My' -Password $secure
    } catch {
        throw "Failed to import PFX '$Path' into Cert:\CurrentUser\My: $($_.Exception.Message)"
    }
    $added = @()
    foreach ($c in @(Get-ChildItem -Path 'Cert:\CurrentUser\My' -ErrorAction SilentlyContinue)) {
        if (-not $before.ContainsKey($c.Thumbprint)) { $added += $c.Thumbprint }
    }
    $cert = Get-ChildItem -Path 'Cert:\CurrentUser\My' -ErrorAction SilentlyContinue |
        Where-Object { $_.Thumbprint -eq $thumb } | Select-Object -First 1
    if (-not $cert) { $cert = $imported }
    return [pscustomobject]@{
        Certificate         = $cert
        ImportedThumbprints = $added
        Source              = "temporary import from PFX ($thumb)"
    }
}

function Set-ReleaseSignature {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
        [string]$TimestampUrl
    )
    if (-not (Test-Path -LiteralPath $FilePath -PathType Leaf)) {
        throw "Cannot sign missing file: $FilePath"
    }
    $signParams = @{
        FilePath      = $FilePath
        Certificate   = $Certificate
        HashAlgorithm = 'SHA256'
    }
    $useTimestamp = -not [string]::IsNullOrWhiteSpace($TimestampUrl)
    if ($useTimestamp) { $signParams['TimestampServer'] = $TimestampUrl }

    $null = Set-AuthenticodeSignature @signParams

    $verify = Get-AuthenticodeSignature -FilePath $FilePath
    if ($verify.Status -ne 'Valid') {
        throw "Signature verification FAILED for $FilePath. Status: $($verify.Status). Message: $($verify.StatusMessage)"
    }
    if (-not $verify.SignerCertificate) {
        throw "File $FilePath reports Status=Valid but has no SignerCertificate."
    }
    if ($verify.SignerCertificate.Thumbprint -ne $Certificate.Thumbprint) {
        throw "File $FilePath was signed by thumbprint $($verify.SignerCertificate.Thumbprint), expected $($Certificate.Thumbprint)."
    }
    if ($useTimestamp -and -not $verify.TimeStamperCertificate) {
        throw "File $FilePath is signed but NOT timestamped (timestamp server '$TimestampUrl' did not produce a countersignature)."
    }
    $tsText = if ($verify.TimeStamperCertificate) { "timestamped by $($verify.TimeStamperCertificate.Subject)" } else { 'no timestamp' }
    Write-Ok "Signed $(Split-Path -Leaf $FilePath): Status=Valid, signer=$($verify.SignerCertificate.Subject), $tsText"
    return $verify
}

function Sync-InstallerSourceExe {
    <#
        installer.iss ships with [Files] Source pointing at a build path. If that path is not the
        dist\publish\LaptopedWM.exe we just built, copy the freshly published exe there so ISCC
        packages the current (signed) binary without editing installer.iss.
    #>
    param(
        [Parameter(Mandatory = $true)][string]$IssPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$SourceExe
    )
    $sourceFull = [System.IO.Path]::GetFullPath($SourceExe)
    $text = Get-Content -Raw -LiteralPath $IssPath
    $entries = [regex]::Matches($text, '(?im)^\s*Source\s*:\s*"([^"]+)"')
    if ($entries.Count -eq 0) {
        Write-Warning "No [Files] Source entries found in installer.iss."
        return
    }
    foreach ($m in $entries) {
        $rel = $m.Groups[1].Value
        if ($rel -match '[*?]') { continue }
        $full = [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $rel))
        if ([System.IO.Path]::GetFileName($full) -ieq 'LaptopedWM.exe') {
            if ($full -ieq $sourceFull) { continue }
            $dir = Split-Path -Parent $full
            if (-not (Test-Path -LiteralPath $dir)) {
                New-Item -ItemType Directory -Path $dir -Force | Out-Null
            }
            Copy-Item -LiteralPath $sourceFull -Destination $full -Force
            Write-Host "  installer.iss sources '$rel'; copied the freshly built exe there so ISCC packages the release binary."
        } elseif (-not (Test-Path -LiteralPath $full)) {
            Write-Warning "installer.iss [Files] Source not found: $rel"
        }
    }
}

# ---------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------

$RepoRoot = Split-Path -Parent $PSScriptRoot
$CsprojPath = Join-Path $RepoRoot 'LaptopedWM.csproj'
$IssPath = Join-Path $RepoRoot 'installer.iss'
$DistDir = Join-Path $RepoRoot 'dist'
$PublishDir = Join-Path $DistDir 'publish'
$PublishedExe = Join-Path $PublishDir 'LaptopedWM.exe'
$ReleaseExe = Join-Path $DistDir 'LaptopedWM.exe'
$SetupExe = Join-Path $DistDir 'LaptopedWMSetup.exe'
$SumsPath = Join-Path $DistDir 'SHA256SUMS.txt'

if (-not (Test-Path -LiteralPath $CsprojPath -PathType Leaf)) {
    throw "LaptopedWM.csproj not found at $CsprojPath (run this script from the repository's scripts folder)."
}

# ---------------------------------------------------------------------------
# Parameter normalisation & preflight (nothing is modified before this passes)
# ---------------------------------------------------------------------------

$PfxPath = if ($null -eq $PfxPath) { '' } else { $PfxPath.Trim() }
$CertificateThumbprint = if ($null -eq $CertificateThumbprint) { '' } else { $CertificateThumbprint.Trim() }
$TimestampUrl = if ($null -eq $TimestampUrl) { '' } else { $TimestampUrl.Trim() }

if ($PfxPath -and $CertificateThumbprint) {
    throw "Specify either -PfxPath/SIGN_PFX_PATH or -CertificateThumbprint/SIGN_CERT_THUMBPRINT, not both."
}

$signingRequested = ($PfxPath -ne '') -or ($CertificateThumbprint -ne '')

if ($RequireSignature -and -not $signingRequested) {
    throw @"
-RequireSignature was set but no signing certificate is configured.
Set SIGN_PFX_PATH (with SIGN_PFX_PASSWORD) or SIGN_CERT_THUMBPRINT, or pass -PfxPath / -CertificateThumbprint.
A trusted OV/EV code-signing certificate or Azure Trusted Signing is required to avoid SmartScreen warnings;
self-signed certificates are not accepted by this script.
"@
}

if ($PfxPath) {
    if (-not (Test-Path -LiteralPath $PfxPath -PathType Leaf)) {
        throw "PFX file not found: $PfxPath"
    }
    $PfxPath = (Resolve-Path -LiteralPath $PfxPath).Path
    if ([string]::IsNullOrEmpty($env:SIGN_PFX_PASSWORD)) {
        throw "SIGN_PFX_PASSWORD environment variable is not set (required for PFX signing). The password is only read from the environment, never from a parameter."
    }
} elseif ($CertificateThumbprint) {
    $normalized = ($CertificateThumbprint -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
    if ($normalized.Length -ne 40) {
        throw "Certificate thumbprint '$CertificateThumbprint' is not a 40-character hexadecimal SHA-1 thumbprint."
    }
    $CertificateThumbprint = $normalized
}

# Version: parameter or csproj
$csprojVersion = Get-CsprojVersion -Path $CsprojPath
if (-not $csprojVersion) {
    throw "Could not read <Version> from $CsprojPath."
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $csprojVersion
    Write-Host "Version: $Version (from LaptopedWM.csproj)"
} else {
    $Version = $Version.Trim()
}
if ($Version -notmatch '^\d+\.\d+\.\d+([-.+][0-9A-Za-z.-]+)?$') {
    throw "Invalid version '$Version'. Expected a SemVer-like version such as 1.6.0."
}
if ($Version -ne $csprojVersion) {
    throw "Version mismatch: release version is '$Version' but LaptopedWM.csproj <Version> is '$csprojVersion'. Bump <Version> in LaptopedWM.csproj to '$Version' (or pass -Version $csprojVersion) before releasing."
}

# On GitHub Actions the release must be driven by a v<version> tag that matches the version.
if ($env:GITHUB_ACTIONS -eq 'true') {
    $refName = $env:GITHUB_REF_NAME
    $refType = $env:GITHUB_REF_TYPE
    if ($refType -ne 'tag' -or [string]::IsNullOrEmpty($refName) -or $refName -notmatch '^v(\d+\.\d+\.\d+(?:[-.+][0-9A-Za-z.-]+)?)$') {
        throw "GitHub Actions run must be on a v<major>.<minor>.<patch> tag (GITHUB_REF_TYPE='$refType', GITHUB_REF_NAME='$refName')."
    }
    $tagVersion = $Matches[1]
    if ($tagVersion -ne $Version) {
        throw "Version mismatch: tag '$refName' implies '$tagVersion' but the release version is '$Version'."
    }
    if (-not [string]::IsNullOrWhiteSpace($env:VERSION) -and $env:VERSION.Trim() -ne $Version) {
        throw "Version mismatch: workflow VERSION '$($env:VERSION.Trim())' differs from the release version '$Version'."
    }
    Write-Ok "Tag $refName matches release version $Version"
}

# installer.iss AppVersion must match too (checked even with -SkipBuild or -SkipInstaller).
if (Test-Path -LiteralPath $IssPath -PathType Leaf) {
    $issText = Get-Content -Raw -LiteralPath $IssPath
    $avMatch = [regex]::Match($issText, '(?im)^\s*AppVersion\s*=\s*([^\r\n;]+)')
    if (-not $avMatch.Success) {
        throw "Could not read AppVersion from installer.iss ($IssPath); cannot verify the installer version."
    }
    $issVersion = $avMatch.Groups[1].Value.Trim()
    if ($issVersion -ne $Version) {
        throw "Version mismatch: installer.iss AppVersion is '$issVersion' but the release version is '$Version'. Update AppVersion in installer.iss before releasing."
    }
    Write-Ok "installer.iss AppVersion matches $Version"
} else {
    Write-Warning "installer.iss not found at $IssPath; AppVersion not verified."
}

Write-Host "LaptopedWM release script: version $Version"
Write-Host ("Options: SkipBuild=$SkipBuild SkipInstaller=$SkipInstaller RequireSignature=$RequireSignature NoZip=$NoZip")
if ($PfxPath) {
    Write-Host "Signing: PFX '$PfxPath' (password taken from SIGN_PFX_PASSWORD)"
} elseif ($CertificateThumbprint) {
    Write-Host "Signing: installed certificate thumbprint $CertificateThumbprint"
} else {
    Write-Host "Signing: none configured"
}

# ---------------------------------------------------------------------------
# Main pipeline
# ---------------------------------------------------------------------------

$importedForCleanup = @()
$tempDirs = New-Object System.Collections.Generic.List[string]
$signingContext = $null
$dotnetExe = $null
$zipPath = $null
$builtInstaller = $false
$signatureSummary = @{}

try {
    # --- Resolve signing certificate early so bad config fails before a long publish ---
    if ($PfxPath) {
        $plainPassword = $env:SIGN_PFX_PASSWORD
        $ctx = Import-ReleaseCertificate -Path $PfxPath -Password $plainPassword
        $plainPassword = $null
        $importedForCleanup = @($ctx.ImportedThumbprints)
        $signingContext = $ctx
    } elseif ($CertificateThumbprint) {
        $storeHit = Get-CertFromStore -Thumbprint $CertificateThumbprint -Stores @('Cert:\CurrentUser\My', 'Cert:\LocalMachine\My')
        if (-not $storeHit) {
            throw "No certificate with thumbprint $CertificateThumbprint found in Cert:\CurrentUser\My or Cert:\LocalMachine\My."
        }
        $signingContext = [pscustomobject]@{
            Certificate         = $storeHit.Certificate
            ImportedThumbprints = @()
            Source              = "$($storeHit.Store) certificate $CertificateThumbprint"
        }
    }

    if ($signingContext) {
        $cert = $signingContext.Certificate
        $cleanupNow = {
            param([string[]]$Thumbs)
            foreach ($t in $Thumbs) {
                $p = "Cert:\CurrentUser\My\$t"
                if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue }
            }
        }
        if ($cert.Subject -eq $cert.Issuer) {
            & $cleanupNow $importedForCleanup
            $importedForCleanup = @()
            throw "Refusing to sign with self-signed certificate '$($cert.Subject)' ($($cert.Thumbprint)). Self-signed certificates do not remove SmartScreen warnings; use a real OV/EV code-signing certificate or Azure Trusted Signing."
        }
        if (-not (Test-CodeSigningEku -Certificate $cert)) {
            Write-Warning "Signing certificate '$($cert.Subject)' has no Code Signing EKU (1.3.6.1.5.5.7.3.3); signing may fail or be rejected by Windows."
        }
        $now = Get-Date
        if ($cert.NotAfter -lt $now) {
            throw "Signing certificate '$($cert.Subject)' expired on $($cert.NotAfter.ToString('yyyy-MM-dd'))."
        } elseif ($cert.NotAfter -lt $now.AddDays(30)) {
            Write-Warning "Signing certificate '$($cert.Subject)' expires soon ($($cert.NotAfter.ToString('yyyy-MM-dd')))."
        }
        Write-Host "Signing certificate: $($cert.Subject) | thumbprint $($cert.Thumbprint) | expires $($cert.NotAfter.ToString('yyyy-MM-dd')) | $($signingContext.Source)" -ForegroundColor Green
    } else {
        Write-UnsignedWarning
    }

    # --- 1. Publish ---
    if (-not $SkipBuild) {
        $dotnet = Resolve-DotNet
        $dotnetExe = $dotnet.Path
        Write-Section "Publishing LaptopedWM $Version (Release, win-x64, self-contained, single-file)"
        Write-Host "  dotnet: $dotnetExe"
        Write-Host "  SDK:    $($dotnet.Sdks -join '; ')"
        if (-not (Test-Path -LiteralPath $DistDir)) {
            New-Item -ItemType Directory -Path $DistDir -Force | Out-Null
        }
        $stagingDir = Join-Path $DistDir ('publish.tmp-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
        $tempDirs.Add($stagingDir)
        Push-Location $RepoRoot
        try {
            & $dotnetExe publish 'LaptopedWM.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $stagingDir
            $publishExit = $LASTEXITCODE
        } finally {
            Pop-Location
        }
        if ($publishExit -ne 0) {
            throw "dotnet publish failed with exit code $publishExit."
        }
        $stagedExe = Join-Path $stagingDir 'LaptopedWM.exe'
        if (-not (Test-Path -LiteralPath $stagedExe -PathType Leaf)) {
            throw "dotnet publish did not produce '$stagedExe'. Check the publish properties and project output."
        }
        $extraFiles = @(Get-ChildItem -LiteralPath $stagingDir -Force | Where-Object { $_.Name -ne 'LaptopedWM.exe' })
        if ($extraFiles.Count -gt 0) {
            Write-Warning ("Publish output contains files besides LaptopedWM.exe (single-file publish may not have applied): " + (($extraFiles | ForEach-Object { $_.Name }) -join ', '))
        }
        $publishPlaced = $false
        if (Test-Path -LiteralPath $PublishDir) {
            try {
                Remove-Item -LiteralPath $PublishDir -Recurse -Force
            } catch {
                $lockedExe = Join-Path $PublishDir 'LaptopedWM.exe'
                if (-not (Test-Path -LiteralPath $lockedExe)) { throw }
                # Windows allows renaming a running exe, so the running app keeps working while
                # the release directory is refreshed. The old image is cleaned up once it exits.
                $oldExe = Join-Path $DistDir ('LaptopedWM.old-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.exe')
                Write-Warning "dist\publish\LaptopedWM.exe is in use (the app is running); moving it to '$oldExe' and replacing it in place. Restart the app to use the new version."
                Move-Item -LiteralPath $lockedExe -Destination $oldExe -Force
                New-Item -ItemType Directory -Path $PublishDir -Force | Out-Null
                Copy-Item -LiteralPath $stagedExe -Destination $lockedExe -Force
                Get-ChildItem -LiteralPath $stagingDir -Force | Where-Object { $_.Name -ne 'LaptopedWM.exe' } | ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $PublishDir $_.Name) -Recurse -Force
                }
                Remove-Item -LiteralPath $stagingDir -Recurse -Force
                # Best effort: succeeds once the old process has exited; otherwise leave the .old file.
                Remove-Item -LiteralPath $oldExe -Force -ErrorAction SilentlyContinue
                if (Test-Path -LiteralPath $oldExe) {
                    Write-Warning "Old running image left at '$oldExe' and will need manual deletion after the app exits."
                }
                $publishPlaced = $true
            }
        }
        if (-not $publishPlaced) {
            Move-Item -LiteralPath $stagingDir -Destination $PublishDir
        }
        Write-Ok "Published dist\publish\LaptopedWM.exe ($([math]::Round((Get-Item -LiteralPath $PublishedExe).Length / 1MB, 1)) MB)"
    } else {
        Write-Section "Skipping dotnet publish (-SkipBuild)"
        if (-not (Test-Path -LiteralPath $PublishedExe -PathType Leaf) -and -not (Test-Path -LiteralPath $ReleaseExe -PathType Leaf)) {
            throw "No existing publish output found at $PublishedExe (and no $ReleaseExe). Run without -SkipBuild."
        }
    }

    # --- Release asset ---
    $installerSourceExe = $null
    if (Test-Path -LiteralPath $PublishedExe -PathType Leaf) {
        if ($SkipBuild) {
            Write-Host "Using existing publish output: $PublishedExe"
        }
        Copy-Item -LiteralPath $PublishedExe -Destination $ReleaseExe -Force
        $installerSourceExe = $PublishedExe
    } elseif ($SkipBuild -and (Test-Path -LiteralPath $ReleaseExe -PathType Leaf)) {
        Write-Warning "dist\publish\LaptopedWM.exe is missing; using the existing dist\LaptopedWM.exe as the release binary."
        $installerSourceExe = $ReleaseExe
    } else {
        throw "Release executable missing: $ReleaseExe"
    }
    Write-Ok "Release asset ready: dist\LaptopedWM.exe ($([math]::Round((Get-Item -LiteralPath $ReleaseExe).Length / 1MB, 1)) MB)"

    $vi = (Get-Item -LiteralPath $ReleaseExe).VersionInfo
    if ($vi.ProductVersion) {
        if (-not $vi.ProductVersion.StartsWith($Version, [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Warning "LaptopedWM.exe reports ProductVersion '$($vi.ProductVersion)' but the release version is '$Version'. Was <Version> bumped in LaptopedWM.csproj before publishing?"
        } else {
            Write-Ok "Executable metadata: ProductVersion=$($vi.ProductVersion), FileVersion=$($vi.FileVersion)"
        }
    }

    # --- 2. Sign the release exe before it goes into the zip and installer ---
    if ($signingContext) {
        Write-Section "Signing dist\LaptopedWM.exe"
        try {
            $signatureSummary[$ReleaseExe] = Set-ReleaseSignature -FilePath $ReleaseExe -Certificate $signingContext.Certificate -TimestampUrl $TimestampUrl
        } catch {
            throw "Code signing of $ReleaseExe failed: $($_.Exception.Message)"
        }
    }

    # --- 3. Zip (contains only the signed LaptopedWM.exe, no nested folder) ---
    if (-not $NoZip) {
        Write-Section "Creating dist\LaptopedWM-v$Version-win-x64.zip"
        $zipPath = Join-Path $DistDir "LaptopedWM-v$Version-win-x64.zip"
        $zipStaging = Join-Path ([System.IO.Path]::GetTempPath()) ('LaptopedWM-zip-' + [guid]::NewGuid().ToString('N'))
        $tempDirs.Add($zipStaging)
        try {
            New-Item -ItemType Directory -Path $zipStaging -Force | Out-Null
            Copy-Item -LiteralPath $ReleaseExe -Destination (Join-Path $zipStaging 'LaptopedWM.exe') -Force
            if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
            Compress-Archive -Path (Join-Path $zipStaging 'LaptopedWM.exe') -DestinationPath $zipPath -CompressionLevel Optimal
        } finally {
            if (Test-Path -LiteralPath $zipStaging) { Remove-Item -LiteralPath $zipStaging -Recurse -Force -ErrorAction SilentlyContinue }
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            $entryNames = @($archive.Entries | ForEach-Object { $_.FullName })
        } finally {
            $archive.Dispose()
        }
        if ($entryNames.Count -ne 1 -or $entryNames[0] -ne 'LaptopedWM.exe') {
            throw "Zip verification failed: expected a single entry 'LaptopedWM.exe', found: $($entryNames -join ', ')"
        }
        Write-Ok "Zip ready: dist\$(Split-Path -Leaf $zipPath) ($([math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 1)) MB, single entry LaptopedWM.exe)"
    } else {
        Write-Section "Skipping zip (-NoZip)"
        $existingZips = @(Get-ChildItem -LiteralPath $DistDir -Filter 'LaptopedWM-v*-win-x64.zip' -ErrorAction SilentlyContinue)
        if ($existingZips.Count -gt 0) {
            Write-Warning ("-NoZip: existing zip(s) in dist are NOT regenerated and will not be hashed: " + (($existingZips | ForEach-Object { $_.Name }) -join ', '))
        }
    }

    # --- 4. Installer ---
    if (-not $SkipInstaller) {
        Write-Section "Installer (Inno Setup)"
        if (-not (Test-Path -LiteralPath $IssPath -PathType Leaf)) {
            Write-Warning "installer.iss not found at $IssPath - installer build skipped."
        } else {
            Sync-InstallerSourceExe -IssPath $IssPath -RepoRoot $RepoRoot -SourceExe $installerSourceExe

            $iscc = Find-Iscc
            if (-not $iscc) {
                Write-Warning "ISCC.exe (Inno Setup 6) was not found on PATH or in 'C:\Program Files (x86)\Inno Setup 6', 'C:\Program Files\Inno Setup 6' or '%LOCALAPPDATA%\Programs\Inno Setup 6'. Installer build SKIPPED. Install Inno Setup 6 (https://jrsoftware.org/isdl.php) to produce dist\LaptopedWMSetup.exe."
            } else {
                Write-Host "  ISCC: $iscc"
                if (Test-Path -LiteralPath $SetupExe) { Remove-Item -LiteralPath $SetupExe -Force }
                $isccStarted = Get-Date
                Push-Location $RepoRoot
                try {
                    & $iscc $IssPath
                    $isccExit = $LASTEXITCODE
                } finally {
                    Pop-Location
                }
                if ($isccExit -ne 0) {
                    throw "ISCC failed with exit code $isccExit."
                }
                if (-not (Test-Path -LiteralPath $SetupExe -PathType Leaf)) {
                    throw "ISCC finished but '$SetupExe' was not created. Check OutputDir/OutputBaseFilename in installer.iss."
                }
                $setupItem = Get-Item -LiteralPath $SetupExe
                if ($setupItem.LastWriteTime -lt $isccStarted.AddSeconds(-5)) {
                    throw "Existing '$SetupExe' was not refreshed by ISCC."
                }
                $builtInstaller = $true
                Write-Ok "Installer built: dist\LaptopedWMSetup.exe ($([math]::Round($setupItem.Length / 1MB, 1)) MB)"

                if ($signingContext) {
                    Write-Section "Signing dist\LaptopedWMSetup.exe"
                    try {
                        $signatureSummary[$SetupExe] = Set-ReleaseSignature -FilePath $SetupExe -Certificate $signingContext.Certificate -TimestampUrl $TimestampUrl
                    } catch {
                        throw "Code signing of $SetupExe failed: $($_.Exception.Message)"
                    }
                }
            }
        }
        if (-not $builtInstaller -and (Test-Path -LiteralPath $SetupExe)) {
            Write-Warning "Installer was not rebuilt this run; the existing dist\LaptopedWMSetup.exe is stale and is NOT included in SHA256SUMS.txt."
        }
    } else {
        Write-Section "Skipping installer (-SkipInstaller)"
        if (Test-Path -LiteralPath $SetupExe) {
            Write-Warning "Existing dist\LaptopedWMSetup.exe is stale (installer skipped) and is NOT included in SHA256SUMS.txt."
        }
    }

    # --- 5. Hashes (after signing, for the artifacts produced by this run) ---
    Write-Section "Writing dist\SHA256SUMS.txt"
    $hashTargets = New-Object System.Collections.Generic.List[string]
    $hashTargets.Add($ReleaseExe)
    if ($zipPath -and (Test-Path -LiteralPath $zipPath -PathType Leaf)) { $hashTargets.Add($zipPath) }
    if ($builtInstaller -and (Test-Path -LiteralPath $SetupExe -PathType Leaf)) { $hashTargets.Add($SetupExe) }

    $hashLines = New-Object System.Collections.Generic.List[string]
    $summaryRows = New-Object System.Collections.Generic.List[object]
    foreach ($file in $hashTargets) {
        $leaf = Split-Path -Leaf $file
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        $hashLines.Add("$hash  $leaf")
        if ([System.IO.Path]::GetExtension($file) -ieq '.zip') {
            $sigStatus = 'n/a (archive)'
        } else {
            $sigStatus = (Get-AuthenticodeSignature -FilePath $file).Status.ToString()
        }
        $summaryRows.Add([pscustomobject]@{
            File     = $leaf
            SizeMB   = [math]::Round((Get-Item -LiteralPath $file).Length / 1MB, 2)
            SHA256   = $hash
            Signature = $sigStatus
        })
        Write-Host "  $hash  $leaf"
    }
    $sumsContent = ($hashLines -join "`r`n") + "`r`n"
    [System.IO.File]::WriteAllText($SumsPath, $sumsContent, (New-Object System.Text.UTF8Encoding($false)))
    Write-Ok "SHA256SUMS.txt written (UTF-8 without BOM, $($hashLines.Count) entries)"

    # --- 6. Summary ---
    Write-Section "Release summary (v$Version)"
    $summaryRows | Format-Table -AutoSize | Out-String | Write-Host
    if ($signingContext) {
        Write-Ok "Signed artifacts verified: Get-AuthenticodeSignature Status = Valid"
    } else {
        Write-Warning "Release artifacts are UNSIGNED (no signing certificate configured). SmartScreen warnings will remain for downloaders; a trusted OV/EV code-signing certificate or Azure Trusted Signing is required."
    }
    Write-Host ""
    Write-Host "Next steps (not performed by this script):"
    $uploadList = @('dist\LaptopedWM.exe', 'dist\SHA256SUMS.txt')
    if ($zipPath) { $uploadList += ('dist\' + (Split-Path -Leaf $zipPath)) }
    if ($builtInstaller) { $uploadList += 'dist\LaptopedWMSetup.exe' }
    Write-Host "  - Publish a GitHub release (e.g. https://github.com/snassyyyVLR/LaptopedWM/releases/new?tag=v$Version)"
    Write-Host ("    and upload: " + ($uploadList -join ', '))
} finally {
    foreach ($t in $importedForCleanup) {
        $certPath = "Cert:\CurrentUser\My\$t"
        if (Test-Path -LiteralPath $certPath) {
            Remove-Item -LiteralPath $certPath -Force -ErrorAction SilentlyContinue
        }
    }
    foreach ($d in $tempDirs) {
        if ($d -and (Test-Path -LiteralPath $d)) {
            Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
