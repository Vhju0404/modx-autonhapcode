@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

call build.bat
if errorlevel 1 exit /b 1

if not exist "release" mkdir "release"
set "STAGE=release\_stage"
if exist "%STAGE%" rmdir /s /q "%STAGE%"
mkdir "%STAGE%"
mkdir "%STAGE%\game"

copy /Y "ModX_HTeam_AutoNhapCode.exe" "%STAGE%\" >nul
copy /Y "README.md" "%STAGE%\" >nul
copy /Y "HDSD.md" "%STAGE%\" >nul
copy /Y "game\NroClient250.exe" "%STAGE%\game\" >nul
copy /Y "game\nro-swarm.exe" "%STAGE%\game\" >nul
xcopy /E /I /Y /Q "game\assets" "%STAGE%\game\assets\" >nul

set "ZIP=release\ModX_HTeam_AutoNhapCode_v100.zip"
if exist "%ZIP%" del /f /q "%ZIP%"
powershell -NoProfile -Command "Compress-Archive -Path '%STAGE%\*' -DestinationPath '%ZIP%' -CompressionLevel Optimal"
if errorlevel 1 exit /b 1

rmdir /s /q "%STAGE%"
echo === PACKED OK: %ZIP% ===
exit /b 0
