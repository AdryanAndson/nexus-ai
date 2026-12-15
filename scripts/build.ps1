# Compila, testa e empacota o NEXUS AI no seu Windows.
# Requisito: .NET 8 SDK (https://dotnet.microsoft.com/download/dotnet/8.0). Inno Setup 6 é opcional (instalador).
# Uso (PowerShell, na pasta do projeto):  powershell -ExecutionPolicy Bypass -File scripts\build.ps1
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot -Parent)

Write-Host "1/4 Testes do núcleo..." -ForegroundColor Cyan
dotnet run --project tests/Nexus.Tests/Nexus.Tests.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw "Testes falharam" }

Write-Host "2/4 Publicando NexusAI.exe..." -ForegroundColor Cyan
dotnet publish src/Nexus.App/Nexus.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -o publish
if ($LASTEXITCODE -ne 0) { throw "Publicação falhou" }

Write-Host "3/4 Autoteste..." -ForegroundColor Cyan
$p = Start-Process -FilePath publish\NexusAI.exe -ArgumentList '--autoteste', "$PWD\autoteste.txt" -Wait -PassThru
Get-Content autoteste.txt

Write-Host "4/4 Versão portátil..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force dist\NexusAI-portatil | Out-Null
Copy-Item publish\NexusAI.exe dist\NexusAI-portatil\
New-Item dist\NexusAI-portatil\portable.flag -ItemType File -Force | Out-Null
Copy-Item docs\*.md dist\NexusAI-portatil\

$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (Test-Path $iscc) { & $iscc installer\nexus.iss; Write-Host "Instalador: installer\Output\NexusAI-Setup.exe" }
else { Write-Host "Inno Setup não encontrado: instalador não gerado (opcional)." -ForegroundColor Yellow }

Write-Host "Pronto: publish\NexusAI.exe e dist\NexusAI-portatil\" -ForegroundColor Green
