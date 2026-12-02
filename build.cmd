@echo off
rem Builds HatorBatteryTray.exe with the C# compiler that ships with Windows (.NET Framework 4).
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /optimize+ /out:HatorBatteryTray.exe /win32icon:HatorBatteryTray.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll HatorBatteryTray.cs
if errorlevel 1 (echo Build failed.& pause & exit /b 1)
echo Built HatorBatteryTray.exe
