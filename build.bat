@echo off
setlocal enabledelayedexpansion
chcp 65001 >nul

set "ROOT=%~dp0"
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if not exist "%CSC%" (
    echo [ERROR] C# compiler not found: %CSC%
    exit /b 1
)

set "GAME_DIR=%~1"
if "%GAME_DIR%"=="" call :TryDir "%USERPROFILE%\Downloads\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "%ProgramFiles(x86)%\Steam\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "C:\Program Files (x86)\Steam\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "D:\SteamLibrary\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "E:\SteamLibrary\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "%CD%"

if "%GAME_DIR%"=="" (
    echo Usage: build.bat "C:\Path\To\Doodle Empires"
    echo Game folder with Assembly-CSharp.dll and BepInEx 5 was not auto-detected.
    exit /b 1
)

set "MANAGED="
if exist "%GAME_DIR%\Age of Borders_Data\Managed\Assembly-CSharp.dll" set "MANAGED=%GAME_DIR%\Age of Borders_Data\Managed"
if "%MANAGED%"=="" if exist "%GAME_DIR%\Doodle Empires_Data\Managed\Assembly-CSharp.dll" set "MANAGED=%GAME_DIR%\Doodle Empires_Data\Managed"

if "%MANAGED%"=="" (
    echo [ERROR] Could not find Assembly-CSharp.dll inside "%GAME_DIR%"
    exit /b 1
)

set "BEP_CORE=%GAME_DIR%\BepInEx\core"
if not exist "%BEP_CORE%\BepInEx.dll" (
    echo [ERROR] BepInEx 5 x64 not found at "%BEP_CORE%".
    echo Download BepInEx 5.x win_x64 and unpack it into your game folder first.
    exit /b 1
)

set "OUT_DIR=%ROOT%dist\DoodleEmpiresRU"
if not exist "%OUT_DIR%" mkdir "%OUT_DIR%"
if exist "%OUT_DIR%\DoodleEmpiresRU.dll" del /q "%OUT_DIR%\DoodleEmpiresRU.dll"

set "RSP=%TEMP%\age_of_borders_build.rsp"
> "%RSP%" (
    echo /nologo
    echo /target:library
    echo /optimize+
    echo /out:"%OUT_DIR%\DoodleEmpiresRU.dll"
    echo /r:"%MANAGED%\mscorlib.dll"
    echo /r:"%MANAGED%\netstandard.dll"
    echo /r:"%MANAGED%\System.dll"
    echo /r:"%MANAGED%\System.Core.dll"
    echo /r:"%MANAGED%\Assembly-CSharp.dll"
    echo /r:"%MANAGED%\Unity.TextMeshPro.dll"
    echo /r:"%BEP_CORE%\BepInEx.dll"
    echo /r:"%BEP_CORE%\0Harmony.dll"
    for %%F in ("%MANAGED%\UnityEngine*.dll") do echo /r:"%%~F"
    echo "%ROOT%src\DoodleEmpiresRU.cs"
)

echo Compiling src\DoodleEmpiresRU.cs using references from:
echo   %MANAGED%
"%CSC%" /noconfig /nostdlib+ @"%RSP%"
set "RC=%errorlevel%"
del /q "%RSP%" >nul 2>nul

if not "%RC%"=="0" (
    echo [ERROR] Compilation failed with code %RC%.
    exit /b %RC%
)
if not exist "%OUT_DIR%\DoodleEmpiresRU.dll" (
    echo [ERROR] Output DLL was not produced.
    exit /b 1
)

copy /Y "%ROOT%assets\translations.tsv" "%OUT_DIR%\translations.tsv" >nul
copy /Y "%ROOT%assets\PlaypenSans-ExtraBold.ttf" "%OUT_DIR%\PlaypenSans-ExtraBold.ttf" >nul
copy /Y "%ROOT%assets\app_icon.ico" "%OUT_DIR%\app_icon.ico" >nul

echo.
echo [OK] Built plugin into:
echo   %OUT_DIR%
echo Copy the DoodleEmpiresRU folder into "%GAME_DIR%\BepInEx\plugins\" to run.
exit /b 0

:TryDir
if exist "%~1\Age of Borders_Data\Managed\Assembly-CSharp.dll" set "GAME_DIR=%~1"
if exist "%~1\Doodle Empires_Data\Managed\Assembly-CSharp.dll" set "GAME_DIR=%~1"
exit /b 0
