$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

# Hardware-free acceptance tests. All compiler outputs stay in a unique TEMP
# directory. Settings tests use temporary paths; UI tests inject a fake HID
# controller and temporary NativeSettingsStore before initialization.
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Windows .NET Framework C# compiler not found.' }

# Match the application build references, language version, and target platform.
$references = @('System.dll', 'System.Core.dll', 'System.Xaml.dll', 'System.Web.Extensions.dll', 'System.Windows.Forms.dll') |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$references += @('PresentationCore.dll', 'PresentationFramework.dll', 'WindowsBase.dll') |
    ForEach-Object { '/reference:' + (Join-Path $wpf $_) }
$outputDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('x23-native-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $outputDirectory | Out-Null
$results = New-Object 'System.Collections.Generic.List[object]'

Write-Host 'Native acceptance: no real HID access and no user AppData reads/writes.'
Write-Host "Temporary compiler outputs: $outputDirectory"

function Invoke-NativeTestSuite {
    param(
        [string] $Name,
        [string] $Main,
        [string[]] $SourceNames,
        [string[]] $ExtraCompilerArguments = @()
    )

    $phase = 'compile'
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $sources = @($SourceNames | ForEach-Object { Join-Path $PSScriptRoot $_ })
        foreach ($source in $sources) {
            if (-not (Test-Path -LiteralPath $source)) { throw "Missing test source: $source" }
        }
        $executable = Join-Path $outputDirectory ($Name + '.exe')
        $compilerArguments = @('/nologo', '/target:exe', '/platform:x64', '/optimize+', '/debug-', '/langversion:5', '/codepage:65001', "/main:$Main", "/out:$executable")
        $compilerArguments += $references
        $compilerArguments += $ExtraCompilerArguments
        $compilerArguments += $sources
        Write-Host "Running $Name"
        & $compiler $compilerArguments
        $compileExit = $LASTEXITCODE
        if ($compileExit -ne 0) {
            $results.Add([pscustomobject]@{ Suite = $Name; Phase = $phase; ExitCode = $compileExit; Milliseconds = $watch.ElapsedMilliseconds })
            return
        }

        $phase = 'run'
        $start = New-Object System.Diagnostics.ProcessStartInfo
        $start.FileName = $executable
        $start.WorkingDirectory = $outputDirectory
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $process = [System.Diagnostics.Process]::Start($start)
        try {
            $stdoutTask = $process.StandardOutput.ReadToEndAsync()
            $stderrTask = $process.StandardError.ReadToEndAsync()
            $completed = $process.WaitForExit(45000)
            if (-not $completed) {
                $process.Kill()
                $process.WaitForExit()
                $exitCode = 124
            }
            else { $exitCode = $process.ExitCode }
            $stdout = $stdoutTask.GetAwaiter().GetResult()
            $stderr = $stderrTask.GetAwaiter().GetResult()
            if ($stdout) { Write-Host $stdout.TrimEnd() }
            if ($stderr) { Write-Host $stderr.TrimEnd() }
            if (-not $completed) { Write-Host "$Name exceeded the 45 second timeout." }
            [System.IO.File]::WriteAllText((Join-Path $outputDirectory ($Name + '.stdout.txt')), $stdout)
            [System.IO.File]::WriteAllText((Join-Path $outputDirectory ($Name + '.stderr.txt')), $stderr)
            $results.Add([pscustomobject]@{ Suite = $Name; Phase = $phase; ExitCode = $exitCode; Milliseconds = $watch.ElapsedMilliseconds })
        }
        finally { $process.Dispose() }
    }
    catch {
        Write-Host ($Name + ': ' + $_.Exception.Message)
        $results.Add([pscustomobject]@{ Suite = $Name; Phase = $phase; ExitCode = 1; Milliseconds = $watch.ElapsedMilliseconds })
    }
}

Invoke-NativeTestSuite -Name 'NativeProtocolTests' -Main 'X23Studio.Native.NativeProtocolTests' `
    -SourceNames @('NativeProtocol.cs', 'NativeProtocolTests.cs') `
    -ExtraCompilerArguments @('/define:NATIVE_PROTOCOL_TESTS')
$productionSources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | Where-Object { $_.Name -notlike '*Tests.cs' } | ForEach-Object { $_.Name })
$resource = '/resource:' + (Join-Path $PSScriptRoot 'NativeWindow.xaml') + ',X23Studio.NativeWindow.xaml'
Invoke-NativeTestSuite -Name 'NativeSettingsTests' -Main 'NativeSettingsTests' `
    -SourceNames ($productionSources + 'tests\NativeSettingsTests.cs') -ExtraCompilerArguments @($resource)
Invoke-NativeTestSuite -Name 'NativeUiTests' -Main 'NativeUiTests' `
    -SourceNames ($productionSources + 'tests\NativeUiTests.cs') -ExtraCompilerArguments @($resource)
foreach ($testName in @('NativeExtendedProtocolTests', 'NativeMacroProtocolTests', 'NativeMacroRecorderTests', 'NativeFeatureStoreTests', 'NativeFeatureUiTests')) {
    $file = 'tests\' + $testName + '.cs'
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot $file)) {
        Invoke-NativeTestSuite -Name $testName -Main $testName -SourceNames ($productionSources + $file) -ExtraCompilerArguments @($resource)
    }
    else { throw "Missing acceptance suite: $file" }
}

$results | Format-Table -AutoSize | Out-Host
$failed = @($results | Where-Object { $_.ExitCode -ne 0 })
Write-Host ("Native suites passed: {0}/8" -f (8 - $failed.Count))
Write-Host "Temporary binaries and logs: $outputDirectory"
if ($results.Count -ne 8 -or $failed.Count -gt 0) { exit 1 }
Write-Host 'NATIVE_ACCEPTANCE_PASS 8'
exit 0
