$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$outDir = Join-Path (Split-Path -Parent $dir) 'AgyDeck'
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

$ico = Join-Path $dir 'agydeck.ico'
$png = Join-Path $dir 'agydeck-256.png'
if (-not (Test-Path $ico) -or -not (Test-Path $png)) {
    & (Join-Path $dir 'generate-icon.ps1')
}

$src = @(
    (Join-Path $dir 'Models.cs'),
    (Join-Path $dir 'Storage.cs'),
    (Join-Path $dir 'AcpClient.cs'),
    (Join-Path $dir 'GeminiApiClient.cs'),
    (Join-Path $dir 'AgyRunner.cs'),
    (Join-Path $dir 'RenderPerf.cs'),
    (Join-Path $dir 'Themes.cs'),
    (Join-Path $dir 'MarkdownView.cs'),
    (Join-Path $dir 'CompanionWindow.cs'),
    (Join-Path $dir 'SpeechBubbleWindow.cs'),
    (Join-Path $dir 'ScreenSnipWindow.cs'),
    (Join-Path $dir 'DrawerWindow.cs'),
    (Join-Path $dir 'App.cs')
)

$outExe = Join-Path $outDir 'AgyDeck.exe'
$manifest = Join-Path $dir 'app.manifest'

$extra = @(
    "/win32manifest:$manifest",
    "/win32icon:$ico",
    "/resource:$ico,AgyDeck.agydeck.ico",
    "/resource:$png,AgyDeck.agydeck-256.png"
)

& $csc /target:winexe /optimize+ /debug- /platform:anycpu /out:$outExe @extra `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.Web.Extensions.dll `
    /r:System.Xaml.dll `
    "/r:$(Join-Path $wpfDir 'WindowsBase.dll')" `
    "/r:$(Join-Path $wpfDir 'PresentationCore.dll')" `
    "/r:$(Join-Path $wpfDir 'PresentationFramework.dll')" `
    $src

if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)" }
Copy-Item -Path $ico -Destination (Join-Path $outDir 'agydeck.ico') -Force
Copy-Item -Path $png -Destination (Join-Path $outDir 'agydeck-256.png') -Force
Write-Host "Built $outExe ($((Get-Item $outExe).Length) bytes)" -ForegroundColor Green
