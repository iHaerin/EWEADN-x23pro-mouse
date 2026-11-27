$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$output = Join-Path $projectRoot 'release\X23-Studio-Native-0.4.0-x64.exe'
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | Where-Object { $_.Name -notlike '*Tests.cs' } | ForEach-Object { $_.FullName }
$references = @('System.dll','System.Core.dll','System.Xaml.dll','System.Web.Extensions.dll','System.Windows.Forms.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$references += @('PresentationCore.dll','PresentationFramework.dll','WindowsBase.dll') | ForEach-Object { '/reference:' + (Join-Path $wpf $_) }
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Windows .NET Framework C# compiler not found.' }
foreach ($source in $sources) { if (-not (Test-Path -LiteralPath $source)) { throw "Missing source: $source" } }
$release = Split-Path -Parent $output
if (-not (Test-Path -LiteralPath $release)) { New-Item -ItemType Directory -Path $release | Out-Null }
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /debug- /langversion:5 /codepage:65001 /main:X23Studio.Native.NativeApp "/out:$output" "/win32icon:$(Join-Path $projectRoot 'build\icon.ico')" "/resource:$(Join-Path $PSScriptRoot 'NativeWindow.xaml'),X23Studio.NativeWindow.xaml" $references $sources
if ($LASTEXITCODE -ne 0) { throw 'Native compilation failed.' }
Get-Item -LiteralPath $output | Select-Object FullName,Length,LastWriteTime
