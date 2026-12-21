@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "GO_BIN=%USERPROFILE%\sdk\go1.20.14\bin\go.exe"
if not exist "%GO_BIN%" (
    echo [WARN] Khong thay go1.20.14 tai %GO_BIN%, fallback go mac dinh - co the khong chay tren Win 2012 R2
    set "GO_BIN=go"
)

set "PATH=%USERPROFILE%\.cargo\bin;%PATH%"
set "CARGO_TC=+1.77.2-x86_64-pc-windows-gnu"
rustup toolchain list | findstr /C:"1.77.2-x86_64-pc-windows-gnu" >nul 2>&1
if errorlevel 1 (
    echo [WARN] Khong thay Rust 1.77.2-x86_64-pc-windows-gnu, fallback toolchain mac dinh
    set "CARGO_TC="
)

echo === [1/5] Publish .NET 10 Win32 Client (game\NroClient250.exe) + Selftest ===
if not exist "game" mkdir "game"
if not exist "game\assets\files" (
    echo [ERROR] Thieu thu muc game\assets\files!
    exit /b 1
)
dotnet publish "client\src\NroClientBase.csproj" -c Release -r win-x64 --self-contained true ^
  -p:PublishAot=false -p:PublishSingleFile=true -p:PublishTrimmed=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true ^
  -p:DebugType=none -p:DebugSymbols=false -o "game" -v minimal
if errorlevel 1 exit /b 1

"game\NroClient250.exe" --selftest
if errorlevel 1 exit /b 1

echo === [2/5] Test and Build Rust IOCP Swarm (game\nro-swarm.exe) ===
pushd swarm-rs
set "UP_ESC=%USERPROFILE:\=\\%"
set "CD_ESC=%CD:\=\\%"
cargo %CARGO_TC% test --quiet --config "build.rustflags=[\"--remap-path-prefix=%UP_ESC%=/u\",\"--remap-path-prefix=%CD_ESC%=/src\"]"
if errorlevel 1 (popd & exit /b 1)
cargo %CARGO_TC% build --release --config "build.rustflags=[\"--remap-path-prefix=%UP_ESC%=/u\",\"--remap-path-prefix=%CD_ESC%=/src\"]"
if errorlevel 1 (popd & exit /b 1)
copy /Y "target\release\nro-swarm.exe" "..\game\nro-swarm.exe" >nul
popd

echo === [3/5] Chay Go Unit + Race Tests (%GO_BIN%) ===
"%GO_BIN%" vet ./...
if errorlevel 1 exit /b 1
"%GO_BIN%" test -race -count=1 ./...
if errorlevel 1 exit /b 1

echo === [4/5] Build Go QLTK (ModX_HTeam_AutoNhapCode.exe) ===
if exist "%USERPROFILE%\go\bin\go-winres.exe" (
    "%USERPROFILE%\go\bin\go-winres.exe" make --in "winres\winres.json" --arch amd64
)
set "CGO_ENABLED=0"
"%GO_BIN%" build -trimpath -ldflags="-H windowsgui -s -w" -o "ModX_HTeam_AutoNhapCode.exe" .
if errorlevel 1 exit /b 1

echo === [5/5] BUILD ALL 5/5 OK! ===
exit /b 0
