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
if not exist "packaging\SharpMenu.dll" (
  echo Missing packaging\SharpMenu.dll. Run packaging\Build-SharpShell.ps1 or restore the prebuilt DLL.
  exit /b 1
)
 "%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /out:Sharp.exe ^
   /win32icon:assets\app.ico /win32manifest:assets\app.manifest ^
   /resource:assets\app.ico,Sharp.app.ico /resource:assets\mark.ico,Sharp.mark.ico /resource:assets\welcome.md,Sharp.welcome.md ^
   /resource:packaging\AppxManifest.xml,Sharp.shell.AppxManifest.xml ^
   /resource:packaging\Assets\Square44x44Logo.png,Sharp.shell.Square44x44Logo.png ^
   /resource:packaging\Assets\Square150x150Logo.png,Sharp.shell.Square150x150Logo.png ^
   /resource:packaging\Assets\StoreLogo.png,Sharp.shell.StoreLogo.png ^
   /resource:packaging\SharpMenu.dll,Sharp.shell.SharpMenu.dll ^
   /resource:packaging\Sharp.Sparse.msix,Sharp.shell.Sharp.Sparse.msix ^
   /resource:packaging\Sharp.Sparse.cer,Sharp.shell.Sharp.Sparse.cer ^
   /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
   src\*.cs
if errorlevel 1 (
  echo Build failed.
  exit /b 1
)
echo Built Sharp.exe
