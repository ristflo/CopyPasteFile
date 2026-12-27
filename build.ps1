# Compile without changing the installation, registry or running applications.
param([string]$OutputPath = (Join-Path $PSScriptRoot 'build\CopyPasteFile.exe'), [switch]$TestBuild)

$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }

$exe = [IO.Path]::GetFullPath($OutputPath)
New-Item -ItemType Directory -Force -Path (Split-Path $exe) | Out-Null
$sources = (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Recurse -Filter *.cs -File).FullName
$target = @('/target:winexe')
if ($TestBuild) {
    $target = @('/target:exe', '/main:RegressionTests')
    $sources += (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter *.cs -File).FullName
}
$wpf = Join-Path (Split-Path $csc) 'WPF'
$resources = Get-ChildItem (Join-Path $PSScriptRoot 'ui\*.xaml'), (Join-Path $PSScriptRoot 'conversions.ini'), (Join-Path $PSScriptRoot 'icons\*.ico') |
    ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
& $csc /nologo @target /optimize+ /warnaserror+ "/out:$exe" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Xaml.dll `
    /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Web.Extensions.dll `
    "/reference:$wpf\PresentationFramework.dll" "/reference:$wpf\PresentationCore.dll" "/reference:$wpf\WindowsBase.dll" `
    "/reference:$wpf\UIAutomationTypes.dll" "/win32manifest:$(Join-Path $PSScriptRoot 'app.manifest')" `
    "/win32icon:$(Join-Path $PSScriptRoot 'icons\app.ico')" $resources `
    $sources
if ($LASTEXITCODE -ne 0) { throw "Compilation failed (exit code $LASTEXITCODE)." }
