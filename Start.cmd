@echo off
setlocal
cd /d "%~dp0"
rem Check before csc tries to replace a running executable.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "$m=$null; if ([Threading.Mutex]::TryOpenExisting('Local\kierukedo.Tray',[ref]$m)) { $m.Dispose(); Add-Type -AssemblyName System.Windows.Forms; [void][Windows.Forms.MessageBox]::Show('kierukedo is already running.','kierukedo'); exit 10 }"
if "%errorlevel%"=="10" exit /b 0
set "fx=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%fx%\csc.exe" set "fx=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319"
"%fx%\csc.exe" /nologo /target:winexe /win32icon:kierukedo.ico /out:kierukedo.exe /reference:"%fx%\WPF\UIAutomationClient.dll" /reference:"%fx%\WPF\UIAutomationTypes.dll" /reference:"%fx%\WPF\WindowsBase.dll" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll kierukedo.cs
if errorlevel 1 (
 pause
 exit /b 1
)
start "" "%~dp0kierukedo.exe"
