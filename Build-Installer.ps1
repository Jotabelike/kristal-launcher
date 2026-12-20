param(
    [string] $OutputPath = (Join-Path $PSScriptRoot 'Kristal Launcher Setup.exe'),
    [string] $LauncherPath,
    [string] $CompilerPath,
    [string] $SigningCertificateThumbprint,
    [string] $TimestampServer = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'

if (-not $CompilerPath) {
    $installedCompiler = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($installedCompiler) {
        $CompilerPath = $installedCompiler.Source
    } else {
        $programFolders = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs')) |
            Where-Object { $_ }
        $availableCompilers = foreach ($folder in $programFolders) {
            foreach ($edition in @('Inno Setup 7', 'Inno Setup 6')) {
                $candidate = Join-Path $folder "$edition\ISCC.exe"
                if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                    $candidate
                }
            }
        }
        $CompilerPath = $availableCompilers | Select-Object -First 1
    }
}

if (-not $CompilerPath) {
    throw 'Instala Inno Setup 6.7 o posterior, o indica la ruta de ISCC.exe con -CompilerPath.'
}
$compiler = (Get-Item -LiteralPath $CompilerPath).FullName
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ([IO.Path]::GetExtension($output) -ne '.exe') {
    throw 'El nombre del instalador debe terminar en .exe.'
}

$workspace = Join-Path ([IO.Path]::GetTempPath()) ('Kristal-Installer-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $workspace
$compiledLauncher = Join-Path $workspace 'Kristal Launcher.exe'
$compiledInstaller = Join-Path $workspace 'Setup.exe'

try {
    if ($LauncherPath) {
        $payload = (Get-Item -LiteralPath $LauncherPath).FullName
    } else {
        $null = & (Join-Path $PSScriptRoot 'Build.ps1') -OutputPath $compiledLauncher -SigningCertificateThumbprint $SigningCertificateThumbprint -TimestampServer $TimestampServer
        $payload = $compiledLauncher
    }

    $executable = Get-Item -LiteralPath $payload
    if ($executable.VersionInfo.ProductName -ne 'Kristal Launcher') {
        throw 'El ejecutable indicado no es Kristal Launcher.'
    }
    if ($payload -eq $output) {
        throw 'Usa una ruta distinta para el instalador y el launcher.'
    }
    if ($SigningCertificateThumbprint) {
        $signature = Get-AuthenticodeSignature -LiteralPath $payload
        if ($signature.Status -ne 'Valid' -or !$signature.TimeStamperCertificate -or
            $signature.SignerCertificate.Thumbprint -ne $SigningCertificateThumbprint.Replace(' ', '').ToUpperInvariant()) {
            throw 'Compila primero el launcher con el mismo certificado de firma y una marca de tiempo válida.'
        }
    }

    $version = [Reflection.AssemblyName]::GetAssemblyName($payload).Version
    $productVersion = if ($version.Revision -eq 0) { $version.ToString(3) } else { $version.ToString(4) }
    $script = Join-Path $PSScriptRoot 'installer\KristalLauncher.iss'
    & $compiler "/DLauncherFile=$payload" "/DProductVersion=$productVersion" "/DFileVersion=$version" "/O$workspace" '/FSetup' $script
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $compiledInstaller -PathType Leaf)) {
        throw 'No se pudo compilar el instalador de Kristal Launcher.'
    }
    if ($SigningCertificateThumbprint) {
        $null = & (Join-Path $PSScriptRoot 'Sign-Kristal.ps1') -Path $compiledInstaller -CertificateThumbprint $SigningCertificateThumbprint -TimestampServer $TimestampServer
    }

    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
    [IO.File]::Copy($compiledInstaller, $output, $true)
    Write-Output $output
} finally {
    foreach ($file in @($compiledInstaller, $compiledLauncher)) {
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            Remove-Item -LiteralPath $file
        }
    }
    if (-not (Get-ChildItem -LiteralPath $workspace -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $workspace
    }
}
