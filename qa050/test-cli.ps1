param([switch]$Queue)
$ErrorActionPreference="Stop"
Set-Location -LiteralPath $PSScriptRoot
if(!(Test-Path -LiteralPath ..\OfflineTests.exe)){throw "Run test.ps1 first."}
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /codepage:65001 Live.cs
if($LASTEXITCODE){throw "compile"}
$previous=$env:GUARDIAN_FIXTURE_QUEUE
try{
    $env:GUARDIAN_FIXTURE_QUEUE=if($Queue){"1"}else{"0"}
    python -X utf8 -B -u .\live.py
}finally{$env:GUARDIAN_FIXTURE_QUEUE=$previous}
if($LASTEXITCODE){throw "CLI fixture failed"}
