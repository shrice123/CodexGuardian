$ErrorActionPreference = "Stop"
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    $cc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    New-Item -ItemType Directory -Path .\bin\app -Force | Out-Null
    & $cc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:bin\app\CodexGuardian.exe `
        /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
        '/recurse:src\*.cs'
    if ($LASTEXITCODE) { throw "Compilation failed" }

    # The tray opens the help file next to the executable.
    Copy-Item -LiteralPath '.\docs\使用说明.txt', '.\docs\高级设置与故障排查.txt' -Destination .\bin\app -Force
} finally {
    Pop-Location
}
