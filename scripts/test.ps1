$ErrorActionPreference = "Stop"
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    & "$PSScriptRoot\build.ps1"
    $exe = (Resolve-Path .\bin\app\CodexGuardian.exe).Path
    $p = Start-Process -FilePath $exe -ArgumentList "--test" -WindowStyle Hidden -Wait -PassThru
    Get-Content .\bin\app\test.txt -Encoding UTF8
    if ($p.ExitCode -ne 0) { throw "Rule tests failed" }

    $cc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    New-Item -ItemType Directory -Path .\bin\tests -Force | Out-Null
    & $cc /nologo /target:exe /main:Integration /define:TEST /platform:x64 /optimize+ /codepage:65001 `
        /out:bin\tests\OfflineTests.exe /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll `
        /reference:System.Drawing.dll '/recurse:src\*.cs' 'tests\*.cs'
    if ($LASTEXITCODE) { throw "Test compilation failed" }
    & .\bin\tests\OfflineTests.exe
    if ($LASTEXITCODE) { throw "Offline tests failed" }
} finally {
    Pop-Location
}
