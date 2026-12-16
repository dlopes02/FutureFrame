@echo off
setlocal
cd /d "%~dp0"
title FutureFrame

rem 1) Executavel ja gerado -> abrir logo
if exist "dist\FutureFrame.exe" (
    start "" "dist\FutureFrame.exe"
    exit /b 0
)

rem 2) Primeira utilizacao: gerar o executavel (precisa do .NET 10 SDK)
where dotnet >nul 2>nul
if errorlevel 1 (
    echo Nao foi encontrado o .NET SDK.
    echo Instala o .NET 10 SDK em https://dotnet.microsoft.com/download e volta a abrir este ficheiro.
    pause
    exit /b 1
)

echo A preparar o FutureFrame pela primeira vez (demora cerca de 1 minuto)...
dotnet publish src\FutureFrame\FutureFrame.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
if errorlevel 1 (
    echo.
    echo Falhou a compilacao. Ve as mensagens acima.
    pause
    exit /b 1
)

start "" "dist\FutureFrame.exe"
exit /b 0
