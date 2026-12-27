# Build the shipping executable and run tests beside their own disposable settings.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$build = Join-Path $root 'build.ps1'
& $build
$folder = Join-Path $root ('build\tests-' + [guid]::NewGuid().ToString())
$exe = Join-Path $folder 'RegressionTests.exe'
try {
    & $build -TestBuild -OutputPath $exe
    & $exe
    if ($LASTEXITCODE -ne 0) { throw "Regression tests failed (exit code $LASTEXITCODE)." }
} finally {
    if (Test-Path -LiteralPath $folder) {
        $resolved = (Resolve-Path -LiteralPath $folder).Path
        if ($resolved -ne $folder -or (Split-Path $resolved) -ne (Join-Path $root 'build')) {
            throw "Unexpected test directory $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
