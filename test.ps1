$ErrorActionPreference = "Stop"
Set-Location -LiteralPath $PSScriptRoot
.\build.ps1
$p=Start-Process -FilePath (Resolve-Path .\CodexGuardian.exe).Path -ArgumentList "--test" -WindowStyle Hidden -Wait -PassThru
Get-Content .\test.txt -Encoding UTF8
if ($p.ExitCode -ne 0) { throw "Rule tests failed" }
$cc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $cc /nologo /target:exe /main:Integration /define:TEST /platform:x64 /optimize+ /codepage:65001 /out:OfflineTests.exe /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll Guardian.cs Tray.cs Dialogs.cs Records.cs NotificationCenter.cs RecoveryMedia.cs RecoveryGoal.cs WindowsSandbox.cs AppServer.cs DesktopDelivery.cs Checkpoint.cs Rules.cs Data.cs SilentProgress.cs Checks.cs Startup.cs Integration.cs RecoveryTests.cs UiTests.cs
if($LASTEXITCODE -ne 0){exit 1}
.\OfflineTests.exe
if ($LASTEXITCODE -ne 0) {exit 1}
