@echo off
setlocal
cd /d "%~dp0"
set "fx=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%fx%\csc.exe" set "fx=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319"
"%fx%\csc.exe" /nologo /target:winexe /out:kierukedo.exe /reference:"%fx%\WPF\UIAutomationClient.dll" /reference:"%fx%\WPF\UIAutomationTypes.dll" /reference:"%fx%\WPF\WindowsBase.dll" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll kierukedo.cs
if errorlevel 1 (
 pause
 exit /b 1
)
start "" "%~dp0kierukedo.exe"
