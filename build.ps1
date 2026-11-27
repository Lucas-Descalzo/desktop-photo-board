# Compila con el compilador de C# que ya trae Windows (.NET Framework 4.8). No requiere instalar nada.
param([string]$OutDir)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw   = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc  = Join-Path $fw 'csc.exe'
$wpf  = Join-Path $fw 'WPF'
$out  = if ($OutDir) { $OutDir } else { Join-Path $root 'bin' }
New-Item -ItemType Directory -Force $out | Out-Null

$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /optimize+ /platform:anycpu /utf8output `
    "/out:$out\DesktopPhotoBoard.exe" `
    "/win32manifest:$root\src\app.manifest" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll `
    "/r:$wpf\PresentationCore.dll" "/r:$wpf\WindowsBase.dll" `
    $sources

if ($LASTEXITCODE -ne 0) { throw "La compilacion fallo ($LASTEXITCODE)" }
Get-Item "$out\DesktopPhotoBoard.exe" | Select-Object Name, Length, LastWriteTime
