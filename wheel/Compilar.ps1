param(
    [string]$Destino = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Vertical Arcade.exe')
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName)
$build = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    "/out:$Destino", '/r:System.Xml.Linq.dll', '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll', "/r:$wpf\WindowsBase.dll",
    "/r:$wpf\PresentationCore.dll", "/r:$wpf\PresentationFramework.dll",
    '/r:System.Xaml.dll'
)
$icon = Join-Path $PSScriptRoot 'vertical.ico'
if (Test-Path -LiteralPath $icon) { $build += "/win32icon:$icon" }
& (Join-Path $framework 'csc.exe') @build @sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
