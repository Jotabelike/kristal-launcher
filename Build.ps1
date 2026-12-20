param(
    [string] $OutputPath = (Join-Path $PSScriptRoot 'Kristal Launcher.exe'),
    [string] $SigningCertificateThumbprint,
    [string] $TimestampServer = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}

$compiler = Join-Path $framework 'csc.exe'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$options = @(
    '/nologo'
    '/target:winexe'
    '/optimize+'
    '/codepage:65001'
    "/out:$output"
    "/win32icon:$(Join-Path $PSScriptRoot 'assets\kristal.ico')"
    "/reference:$(Join-Path $framework 'WPF\WindowsBase.dll')"
    "/reference:$(Join-Path $framework 'WPF\PresentationCore.dll')"
    "/reference:$(Join-Path $framework 'WPF\PresentationFramework.dll')"
    "/reference:$(Join-Path $framework 'System.Xaml.dll')"
    "/reference:$(Join-Path $framework 'System.IO.Compression.dll')"
    "/reference:$(Join-Path $framework 'System.IO.Compression.FileSystem.dll')"
    "/reference:$(Join-Path $framework 'System.Net.Http.dll')"
    "/reference:$(Join-Path $framework 'System.Windows.Forms.dll')"
    "/reference:$(Join-Path $framework 'System.Security.dll')"
    "/reference:$(Join-Path $framework 'System.Web.Extensions.dll')"
    "/reference:$(Join-Path $framework 'System.Xml.Linq.dll')"
    "/reference:$(Join-Path $framework 'WPF\UIAutomationTypes.dll')"
    "/resource:$(Join-Path $PSScriptRoot 'src\Launcher.xaml'),Launcher.xaml"
    "/resource:$(Join-Path $PSScriptRoot 'src\Strings.en-US.tsv'),Strings.en-US.tsv"
    "/resource:$(Join-Path $PSScriptRoot 'assets\kristal.png'),kristal.png"
    "/resource:$(Join-Path $PSScriptRoot 'assets\geode-outline.png'),geode-outline.png"
    "/resource:$(Join-Path $PSScriptRoot 'assets\credits.txt'),credits.txt"
    (Join-Path $PSScriptRoot 'src\ActivityCapsule.cs')
    (Join-Path $PSScriptRoot 'src\AppearanceStore.cs')
    (Join-Path $PSScriptRoot 'src\BrandHeading.cs')
    (Join-Path $PSScriptRoot 'src\ButtonPressSound.cs')
    (Join-Path $PSScriptRoot 'src\DownloadCapsule.cs')
    (Join-Path $PSScriptRoot 'src\GameAccountSession.cs')
    (Join-Path $PSScriptRoot 'src\GameAmbientLight.cs')
    (Join-Path $PSScriptRoot 'src\GameNotifications.cs')
    (Join-Path $PSScriptRoot 'src\GameProfile.cs')
    (Join-Path $PSScriptRoot 'src\GameProfileArtwork.cs')
    (Join-Path $PSScriptRoot 'src\GameSession.cs')
    (Join-Path $PSScriptRoot 'src\GameTranslation.cs')
    (Join-Path $PSScriptRoot 'src\TranslationSession.cs')
    (Join-Path $PSScriptRoot 'src\GdpsGameSupport.cs')
    (Join-Path $PSScriptRoot 'src\GdpsPanel.cs')
    (Join-Path $PSScriptRoot 'src\GdpsServers.cs')
    (Join-Path $PSScriptRoot 'src\GeodeCatalog.cs')
    (Join-Path $PSScriptRoot 'src\GeodeDetails.cs')
    (Join-Path $PSScriptRoot 'src\GeodeBrowser.cs')
    (Join-Path $PSScriptRoot 'src\GeodeDownloadIndex.cs')
    (Join-Path $PSScriptRoot 'src\GeodeLaunchIndicator.cs')
    (Join-Path $PSScriptRoot 'src\GeodePanel.cs')
    (Join-Path $PSScriptRoot 'src\GeodeSaveData.cs')
    (Join-Path $PSScriptRoot 'src\GeodeUpdates.cs')
    (Join-Path $PSScriptRoot 'src\PointerDrag.cs')
    (Join-Path $PSScriptRoot 'src\SmoothScroll.cs')
    (Join-Path $PSScriptRoot 'src\Installation.cs')
    (Join-Path $PSScriptRoot 'src\LaunchSettings.cs')
    (Join-Path $PSScriptRoot 'src\GameProfiles.cs')
    (Join-Path $PSScriptRoot 'src\GameBackups.cs')
    (Join-Path $PSScriptRoot 'src\TexturePacks.cs')
    (Join-Path $PSScriptRoot 'src\TexturePacksPanel.cs')
    (Join-Path $PSScriptRoot 'src\TextureWorkshop.cs')
    (Join-Path $PSScriptRoot 'src\TextureWorkshopPanel.cs')
    (Join-Path $PSScriptRoot 'src\BackupPanel.cs')
    (Join-Path $PSScriptRoot 'src\DiagnosticsPanel.cs')
    (Join-Path $PSScriptRoot 'src\LauncherLog.cs')
    (Join-Path $PSScriptRoot 'src\LauncherUpdates.cs')
    (Join-Path $PSScriptRoot 'src\LauncherUpdateInstaller.cs')
    (Join-Path $PSScriptRoot 'src\LauncherUpdatePanel.cs')
    (Join-Path $PSScriptRoot 'src\MusicAudio.cs')
    (Join-Path $PSScriptRoot 'src\MusicCapsule.cs')
    (Join-Path $PSScriptRoot 'src\MusicLibrary.cs')
    (Join-Path $PSScriptRoot 'src\MusicPanel.cs')
    (Join-Path $PSScriptRoot 'src\NavigationCapsule.cs')
    (Join-Path $PSScriptRoot 'src\NativeGameWindow.cs')
    (Join-Path $PSScriptRoot 'src\NewsFeed.cs')
    (Join-Path $PSScriptRoot 'src\NewsPanel.cs')
    (Join-Path $PSScriptRoot 'src\NotificationAccountStore.cs')
    (Join-Path $PSScriptRoot 'src\NotificationPanel.cs')
    (Join-Path $PSScriptRoot 'src\ProfilePanel.cs')
    (Join-Path $PSScriptRoot 'src\Program.cs')
    (Join-Path $PSScriptRoot 'src\StartButtonAnimation.cs')
    (Join-Path $PSScriptRoot 'src\StartupIntro.cs')
    (Join-Path $PSScriptRoot 'src\TaskbarIdentity.cs')
    (Join-Path $PSScriptRoot 'src\ThemeColorPicker.cs')
    (Join-Path $PSScriptRoot 'src\ThemePalette.cs')
    (Join-Path $PSScriptRoot 'src\ThemePanel.cs')
    (Join-Path $PSScriptRoot 'src\UiLanguage.cs')
    (Join-Path $PSScriptRoot 'src\WindowBackdrop.cs')
    (Join-Path $PSScriptRoot 'src\WindowSizing.cs')
)

$musicLibraries = Join-Path $PSScriptRoot 'vendor\music'
$options += "/reference:$(Join-Path $musicLibraries 'NVorbis.dll')"
$options += "/resource:$(Join-Path $musicLibraries 'LICENSES.txt'),music.LICENSES.txt"
foreach ($dependency in @('NVorbis', 'System.Memory', 'System.Buffers', 'System.Runtime.CompilerServices.Unsafe', 'System.Numerics.Vectors', 'System.ValueTuple')) {
    $dependencyPath = Join-Path $musicLibraries "$dependency.dll"
    $options += "/resource:$dependencyPath,music.$dependency.dll"
}

$buttonSound = Join-Path $PSScriptRoot 'assets\button-press.wav'
if (Test-Path -LiteralPath $buttonSound -PathType Leaf) {
    $options += "/resource:$buttonSound,button-press.wav"
}

$spanishPackage = Join-Path $PSScriptRoot 'assets\kristal-spanish.geode'
if (Test-Path -LiteralPath $spanishPackage -PathType Leaf) {
    $options += "/resource:$spanishPackage,game-spanish.geode"
}

$gdpsPackage = Join-Path $PSScriptRoot 'assets\kristal-gdps.geode'
if (Test-Path -LiteralPath $gdpsPackage -PathType Leaf) {
    $options += "/resource:$gdpsPackage,kristal-gdps.geode"
}

& $compiler @options
if ($LASTEXITCODE -ne 0) { throw "No se pudo compilar Kristal Launcher (error $LASTEXITCODE)." }
if ($SigningCertificateThumbprint) {
    $null = & (Join-Path $PSScriptRoot 'Sign-Kristal.ps1') -Path $output -CertificateThumbprint $SigningCertificateThumbprint -TimestampServer $TimestampServer
}
Write-Output $output
