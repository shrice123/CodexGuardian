param([switch]$Queue,[switch]$Side)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (!(Test-Path -LiteralPath "$root\bin\tests\OfflineTests.exe")) { throw "Run scripts\test.ps1 first." }

# Keep the fixture, temporary CODEX_HOME and generated files under bin.
$work = New-Item -ItemType Directory -Path "$root\bin\tests\cli" -Force
$oldSide = $env:GUARDIAN_FIXTURE_SIDE
$previous = $env:GUARDIAN_FIXTURE_QUEUE
Push-Location -LiteralPath $work.FullName
try {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 /out:Live.exe "$root\tests\cli\Live.cs"
    if ($LASTEXITCODE) { throw "CLI fixture compilation failed" }
    Copy-Item -LiteralPath "$root\tests\cli\live.py" -Destination .\live.py -Force
    $env:GUARDIAN_FIXTURE_QUEUE = if ($Queue) { "1" } else { "0" }
    $env:GUARDIAN_FIXTURE_SIDE = if ($Side) { "1" } else { "0" }
    python -X utf8 -B -u .\live.py
    if ($LASTEXITCODE) { throw "CLI fixture failed" }
} finally {
    $env:GUARDIAN_FIXTURE_QUEUE = $previous
    $env:GUARDIAN_FIXTURE_SIDE = $oldSide
    Pop-Location
}
