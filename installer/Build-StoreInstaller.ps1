param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[0-9A-Fa-f]{40}$')]
    [string]$CertificateThumbprint
)

$ErrorActionPreference = 'Stop'

function Invoke-CheckedCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string]$FilePath,

        [Parameter(Mandatory = $true)]
        [string[]]$Arguments,

        [Parameter(Mandatory = $true)]
        [string]$Description
    )

    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Description failed with exit code $LASTEXITCODE."
    }
}

function Get-SignToolPath {
    $fromPath = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($fromPath) {
        return $fromPath.Source
    }

    $kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (-not (Test-Path -LiteralPath $kitsRoot)) {
        throw 'Install the Windows 10/11 SDK so signtool.exe is available.'
    }

    $tool = Get-ChildItem -LiteralPath $kitsRoot -Filter signtool.exe -File -Recurse |
        Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
        Sort-Object -Property FullName -Descending |
        Select-Object -First 1

    if (-not $tool) {
        throw 'signtool.exe was not found in the Windows SDK.'
    }

    return $tool.FullName
}

function Sign-And-VerifyFile {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$SignTool,

        [Parameter(Mandatory = $true)]
        [string]$Thumbprint
    )

    Invoke-CheckedCommand -FilePath $SignTool -Arguments @(
        'sign', '/fd', 'SHA256', '/s', 'My', '/sha1', $Thumbprint,
        '/tr', 'http://timestamp.digicert.com', '/td', 'SHA256', $Path
    ) -Description "Signing $Path"

    Invoke-CheckedCommand -FilePath $SignTool -Arguments @(
        'verify', '/pa', '/all', $Path
    ) -Description "Verifying the signature on $Path"
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appProject = Join-Path $repoRoot 'src\ControlYourDrivers.App\ControlYourDrivers.App.csproj'
$installerScript = Join-Path $repoRoot 'installer\ControlYourDrivers.iss'
$distDirectory = Join-Path $repoRoot 'dist'
$thumbprint = $CertificateThumbprint.Replace(' ', '').ToUpperInvariant()
$certificatePath = "Cert:\CurrentUser\My\$thumbprint"

if (-not (Test-Path -LiteralPath $appProject)) {
    throw "App project was not found: $appProject"
}
if (-not (Test-Path -LiteralPath $installerScript)) {
    throw "Inno Setup script was not found: $installerScript"
}

$certificate = Get-Item -LiteralPath $certificatePath -ErrorAction SilentlyContinue
if (-not $certificate) {
    throw "Certificate $thumbprint is not installed in Cert:\CurrentUser\My. Import the .pfx first."
}
if (-not $certificate.HasPrivateKey) {
    throw "Certificate $thumbprint does not have an accessible private key."
}
if ($certificate.NotBefore -gt (Get-Date) -or $certificate.NotAfter -le (Get-Date)) {
    throw "Certificate $thumbprint is outside its valid date range."
}

$codeSigningOid = '1.3.6.1.5.5.7.3.3'
$ekuOids = @($certificate.EnhancedKeyUsageList | ForEach-Object { $_.ObjectId.Value })
if ($ekuOids.Count -gt 0 -and $codeSigningOid -notin $ekuOids) {
    throw "Certificate $thumbprint does not include the Code Signing enhanced key usage."
}

$signtool = Get-SignToolPath
$innoCompiler = Get-Command iscc -ErrorAction SilentlyContinue
$innoCompilerPath = if ($innoCompiler) { $innoCompiler.Source } else { $null }
if (-not $innoCompilerPath) {
    $fallbackCompiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    if (Test-Path -LiteralPath $fallbackCompiler) {
        $innoCompilerPath = $fallbackCompiler
    }
}
if (-not $innoCompilerPath) {
    throw 'Install Inno Setup 6 so ISCC.exe is available.'
}

$assemblyVersion = $Version
if ($assemblyVersion.Split('.').Count -eq 3) {
    $assemblyVersion = "$assemblyVersion.0"
}

Push-Location $repoRoot
try {
    $outputRoot = [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts'))
    $outputPrefix = $outputRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar

    foreach ($target in @(
        @{ Arch = 'x64'; Rid = 'win-x64'; Platform = 'x64' },
        @{ Arch = 'arm64'; Rid = 'win-arm64'; Platform = 'ARM64' }
    )) {
        $output = [System.IO.Path]::GetFullPath((Join-Path $outputRoot $target.Rid))
        if (-not $output.StartsWith($outputPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean an output outside the artifacts folder: $output"
        }

        if (Test-Path -LiteralPath $output) {
            Remove-Item -LiteralPath $output -Recurse -Force
        }

        Write-Host "Publishing $($target.Rid) as a self-contained .NET app..."
        Invoke-CheckedCommand -FilePath 'dotnet' -Arguments @(
            'publish', $appProject,
            '-c', 'Release',
            '-r', $target.Rid,
            "-p:Platform=$($target.Platform)",
            '-p:SelfContained=true',
            "-p:Version=$Version",
            "-p:AssemblyVersion=$assemblyVersion",
            "-p:FileVersion=$assemblyVersion",
            "-p:InformationalVersion=$Version",
            '-o', $output
        ) -Description "Publishing $($target.Rid)"

        $peFiles = Get-ChildItem -LiteralPath $output -Recurse -File |
            Where-Object { $_.Extension -in @('.exe', '.dll', '.sys') }
        if (-not $peFiles) {
            throw "No PE files were found in $output."
        }

        foreach ($file in $peFiles) {
            Sign-And-VerifyFile -Path $file.FullName -SignTool $signtool -Thumbprint $thumbprint
        }

        New-Item -ItemType Directory -Force -Path $distDirectory | Out-Null
        Write-Host "Building and signing the $($target.Arch) installer..."
        Invoke-CheckedCommand -FilePath $innoCompilerPath -Arguments @(
            "/DArch=$($target.Arch)",
            "/DAppVersion=$Version",
            $installerScript
        ) -Description "Building the $($target.Arch) Inno Setup installer"

        $installer = Join-Path $distDirectory "ControlYourDrivers-Setup-$($target.Arch)-v$Version.exe"
        if (-not (Test-Path -LiteralPath $installer)) {
            throw "Expected installer was not created: $installer"
        }

        Sign-And-VerifyFile -Path $installer -SignTool $signtool -Thumbprint $thumbprint
        Write-Host "Ready for Partner Center: $installer"
    }
}
finally {
    Pop-Location
}
