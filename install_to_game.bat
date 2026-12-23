@echo off
setlocal enabledelayedexpansion
chcp 65001 >nul

set "ROOT=%~dp0"
call "%ROOT%build.bat" "%~1"
if errorlevel 1 exit /b 1

set "GAME_DIR=%~1"
if "%GAME_DIR%"=="" call :TryDir "%USERPROFILE%\Downloads\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "%ProgramFiles(x86)%\Steam\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "C:\Program Files (x86)\Steam\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "D:\SteamLibrary\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "E:\SteamLibrary\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "%CD%"

set "DEST=%GAME_DIR%\BepInEx\plugins\DoodleEmpiresRU"
if not exist "%DEST%" mkdir "%DEST%"
xcopy /E /Y /I "%ROOT%dist\DoodleEmpiresRU\*" "%DEST%\" >nul
if errorlevel 1 (
    echo [ERROR] Failed to copy plugin files. Close the game if it is running and retry.
    exit /b 1
)

echo [OK] Installed Age of Borders plugin into "%DEST%"
exit /b 0

:TryDir
if exist "%~1\BepInEx\core\BepInEx.dll" set "GAME_DIR=%~1"
exit /b 0
