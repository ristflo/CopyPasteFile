# Builds the portable package: dist\CopyPasteFile-<version>-win-portable.zip.
# It holds CopyPasteFile.exe, the README and the license. Next to it goes <zip>.sha256, the checksum that the
# program requires before it installs the package as an update. Run from any folder: tools\make-portable.ps1
# -SkipTests skips the tests.

param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$source = Get-Content -LiteralPath (Join-Path $root 'src\Program.cs') -Raw
$parsed = $null
if ($source -notmatch 'AssemblyVersion\("([0-9.]+)"\)' -or -not [Version]::TryParse($Matches[1], [ref]$parsed)) {
    throw 'No AssemblyVersion in src\Program.cs.'
}
# The zip is named as the program expects it (AppVersions.Display): the third and fourth part only if they are not 0.
$version = if ($parsed.Revision -gt 0) { $parsed.ToString(4) } elseif ($parsed.Build -gt 0) { $parsed.ToString(3) } else { $parsed.ToString(2) }

# The tests build the program, too.
if ($SkipTests) { & (Join-Path $root 'build.ps1') } else { & (Join-Path $root 'tests\run.ps1') }

$dist = Join-Path $root 'dist'
$name = "CopyPasteFile-$version-win-portable"
$stage = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"
$checksum = "$zip.sha256"
foreach ($old in $stage, $zip, $checksum) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force } }

New-Item -ItemType Directory -Path $stage -Force | Out-Null
Copy-Item (Join-Path $root 'build\CopyPasteFile.exe') $stage
Copy-Item (Join-Path $root 'README.md') $stage
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE.txt')
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip

# The format of sha256sum: the hash in lower case, two spaces, the file name.
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($checksum, "$hash  $name.zip`n", (New-Object Text.UTF8Encoding $false))

Write-Host ("Packaged {0} ({1:N0} KB)." -f $zip, ((Get-Item $zip).Length / 1KB))
Write-Host "SHA-256 $hash in $(Split-Path $checksum -Leaf)."
