@echo off
rem Builds Sharp.exe and then the installer in dist\ (needs Inno Setup 6).
setlocal
cd /d "%~dp0"
call build.cmd
if errorlevel 1 exit /b 1

set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if exist "%ISCC%" goto found
set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if exist "%ISCC%" goto found
set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if exist "%ISCC%" goto found
set "ISCC="
for %%I in (ISCC.exe) do set "ISCC=%%~$PATH:I"
if not exist "%ISCC%" goto missing

:found
"%ISCC%" installer.iss
if errorlevel 1 (
  echo Installer build failed.
  exit /b 1
)
echo Built installer in dist\
exit /b 0

:missing
echo Could not find Inno Setup 6. Install it from https://jrsoftware.org/isdl.php
exit /b 1
