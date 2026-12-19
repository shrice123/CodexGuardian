$ErrorActionPreference = "Stop"
Set-Location -LiteralPath $PSScriptRoot
$cc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $cc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:CodexGuardian.exe /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll Guardian.cs Tray.cs Dialogs.cs Records.cs NotificationCenter.cs RecoveryMedia.cs RecoveryGoal.cs WindowsSandbox.cs AppServer.cs DesktopDelivery.cs Checkpoint.cs Rules.cs Data.cs SilentProgress.cs Checks.cs Startup.cs
if ($LASTEXITCODE -ne 0) { throw "Compilation failed" }
