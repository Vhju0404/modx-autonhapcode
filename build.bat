@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo ============================================================
echo   MOD X · H TEAM — Auto Nhap Code v1.1.0 (C# QLTK + Rust)
echo ============================================================

echo [1/4] Rust tests + release build (nro-swarm, nro-client, update)...
set "RUSTFLAGS=-C link-self-contained=yes"
cargo +1.77.2 test --workspace
if errorlevel 1 (echo [ERR] Rust tests failed! & exit /b 1)

set "RUSTFLAGS=-C link-self-contained=yes --remap-path-prefix=%CD%=/src --remap-path-prefix=%USERPROFILE%\.cargo=/cargo"
cargo +1.77.2 build --release --workspace
if errorlevel 1 (echo [ERR] Rust release build failed! & exit /b 1)
set "RUSTFLAGS="

if not exist "game" mkdir "game"
copy /Y "target\release\nro-swarm.exe" "game\nro-swarm.exe" >nul
copy /Y "target\release\nro-client.exe" "game\nro-client.exe" >nul
copy /Y "target\release\update.exe" "update.exe" >nul

echo [2/4] Publish C# .NET 10 Native WinForms QLTK...
dotnet publish "qltk-cs\ModXAutoNhapCodeQltk.csproj" -c Release -r win-x64 --self-contained true -o "qltk-cs\publish"
if errorlevel 1 (echo [ERR] C# QLTK publish failed! & exit /b 1)
copy /Y "qltk-cs\publish\ModX_HTeam_AutoNhapCode.exe" "ModX_HTeam_AutoNhapCode.exe" >nul

echo [3/4] Running binary self-tests...
"game\nro-client.exe" --selftest --smoke-window-ms 400
if errorlevel 1 (echo [ERR] nro-client selftest failed! & exit /b 1)
"update.exe" --selftest
if errorlevel 1 (echo [ERR] update.exe selftest failed! & exit /b 1)
"ModX_HTeam_AutoNhapCode.exe" --selftest
if errorlevel 1 (echo [ERR] C# QLTK selftest failed! & exit /b 1)

echo [4/4] Done! Binaries ready:
dir /B ModX_HTeam_AutoNhapCode.exe update.exe game\nro-swarm.exe game\nro-client.exe
endlocal
