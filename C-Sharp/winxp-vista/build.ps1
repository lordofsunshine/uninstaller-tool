param(
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = $PSScriptRoot
$framework = "net40"
$version = (Get-Content -LiteralPath (Join-Path $root "..\VERSION") -Raw).Trim()
$project = Join-Path $root "src\UninstallerTool\UninstallerTool.csproj"
$tests = Join-Path $root "tests\UninstallerTool.Tests\UninstallerTool.Tests.csproj"
$iss = Join-Path $root "installer\UninstallerTool.iss"
$appDir = Join-Path $root "dist\app"
$installerName = "UninstallerTool-Setup-$version-WindowsXP-Vista.exe"

function Resolve-Dotnet {
    foreach ($candidate in @(
        (Join-Path $env:LOCALAPPDATA "dotnet\dotnet.exe"),
        (Join-Path $env:ProgramFiles "dotnet\dotnet.exe")
    )) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }

    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }

    throw "The .NET SDK was not found."
}

function Sign-File {
    param([Parameter(Mandatory = $true)][string]$Path)

    $thumbprint = $env:UNINSTALLERTOOL_SIGN_CERT_THUMBPRINT
    if ([string]::IsNullOrWhiteSpace($thumbprint)) {
        Write-Warning "Code signing was skipped because UNINSTALLERTOOL_SIGN_CERT_THUMBPRINT is not configured."
        return
    }

    $signTool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($null -eq $signTool) {
        throw "signtool.exe is required when code signing is enabled."
    }

    & $signTool.Source sign /sha1 $thumbprint /fd SHA256 /tr "http://timestamp.digicert.com" /td SHA256 $Path
    if ($LASTEXITCODE -ne 0) {
        throw "Code signing failed for $Path."
    }
}

function Resolve-Iscc {
    foreach ($candidate in @(
        "${env:ProgramFiles(x86)}\Inno Setup 5\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 5\ISCC.exe",
        (Join-Path $root "..\tools\InnoSetup561\ISCC.exe"),
        (Join-Path $root "..\compat\tools\InnoSetup561\ISCC.exe")
    )) {
        if (-not $candidate -or -not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            continue
        }

        $versionText = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($candidate).FileVersion
        if ([string]::IsNullOrWhiteSpace($versionText) -or $versionText -eq "0.0.0.0") {
            $versionText = [System.IO.Path]::GetFileName([System.IO.Path]::GetDirectoryName($candidate)) -replace '^InnoSetup(\d)(\d)(\d)$', '$1.$2.$3'
        }
        $parsedVersion = [version]'0.0'
        if (-not [version]::TryParse($versionText, [ref]$parsedVersion) -or
            $parsedVersion -lt [version]'5.6.1' -or $parsedVersion.Major -ge 6) {
            throw "Inno Setup 5.6.1 is required for Windows XP and Vista. Found: $versionText"
        }

        return $candidate
    }

    throw "Inno Setup 5.6.1 was not found. Download it from https://jrsoftware.org/isdl-old.php"
}

$dotnet = Resolve-Dotnet
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

& $dotnet build $project -c Release -f $framework -v minimal
if ($LASTEXITCODE -ne 0) {
    throw "Application build failed."
}

if (-not $SkipTests) {
    & $dotnet build $tests -c Release -f $framework -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "Test build failed."
    }

    $testExe = Join-Path $root "tests\UninstallerTool.Tests\bin\Release\$framework\UninstallerTool.Tests.exe"
    & $testExe
    if ($LASTEXITCODE -ne 0) {
        throw "Functional tests failed."
    }
}

$builtExecutable = Join-Path $root "src\UninstallerTool\bin\Release\$framework\UninstallerTool.exe"
Sign-File -Path $builtExecutable

if (Test-Path -LiteralPath $appDir) {
    Remove-Item -LiteralPath $appDir -Recurse -Force
}

New-Item -ItemType Directory -Path $appDir -Force | Out-Null
Copy-Item -Path (Join-Path $root "src\UninstallerTool\bin\Release\$framework\*") -Destination $appDir -Recurse -Force

if (-not (Test-Path -LiteralPath (Join-Path $appDir "UninstallerTool.exe") -PathType Leaf)) {
    throw "Missing executable after build."
}

$iscc = Resolve-Iscc
& $iscc "/DAppVersion=$version" $iss
if ($LASTEXITCODE -ne 0) {
    throw "The installer build failed."
}

$installer = Join-Path $root "dist\$installerName"
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) {
    throw "The installer was not produced: $installer"
}

Sign-File -Path $installer

$item = Get-Item -LiteralPath $installer
$hash = Get-FileHash -LiteralPath $installer -Algorithm SHA256
Write-Host ""
Write-Host "Installer: $($item.FullName)"
Write-Host "Size: $([math]::Round($item.Length / 1MB, 2)) MB"
Write-Host "SHA-256: $($hash.Hash)"
