@echo off
setlocal enabledelayedexpansion

set "ROOT=%~dp0"
set "ARG1=%~1"
set "GAME_DIR=%~1"

if "%GAME_DIR%"=="" call :TryDir "%USERPROFILE%\Downloads\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "%ProgramFiles(x86)%\Steam\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "C:\Program Files (x86)\Steam\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "D:\SteamLibrary\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "E:\SteamLibrary\steamapps\common\Doodle Empires"
if "%GAME_DIR%"=="" call :TryDir "%CD%"

if "%GAME_DIR%"=="" (
    echo Game folder with BepInEx 5 was not found automatically.
    echo Drag your game folder onto this window and press Enter:
    set /p "GAME_DIR=> "
    set "GAME_DIR=!GAME_DIR:"=!"
)

call "%ROOT%build.bat" "!GAME_DIR!"
if errorlevel 1 (
    echo.
    if "%ARG1%"=="" pause
    exit /b 1
)

set "DEST=!GAME_DIR!\BepInEx\plugins\DoodleEmpiresRU"
if not exist "!DEST!" mkdir "!DEST!"
xcopy /E /Y /I "%ROOT%dist\DoodleEmpiresRU\*" "!DEST!\" >nul
if errorlevel 1 (
    echo [ERROR] Failed to copy files. Close the game if it is running and retry.
    if "%ARG1%"=="" pause
    exit /b 1
)

echo.
echo [OK] Compiled and installed Age of Borders plugin into:
echo   !DEST!
echo You can now launch the game from "!GAME_DIR!".
if "%ARG1%"=="" pause
exit /b 0

:TryDir
if exist "%~1\BepInEx\core\BepInEx.dll" set "GAME_DIR=%~1"
exit /b 0
