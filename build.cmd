@echo off
rem Builds Sharp.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
rem No SDK, no NuGet, nothing to install.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo Could not find csc.exe at %CSC%
  exit /b 1
)
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /out:Sharp.exe ^
  /win32icon:assets\app.ico /win32manifest:assets\app.manifest ^
  /resource:assets\app.ico,Sharp.app.ico /resource:assets\mark.ico,Sharp.mark.ico /resource:assets\welcome.md,Sharp.welcome.md ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  src\*.cs
if errorlevel 1 (
  echo Build failed.
  exit /b 1
)
echo Built Sharp.exe
