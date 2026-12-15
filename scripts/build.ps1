# Compila, testa e publica localmente no Windows. Requer .NET 8 SDK (https://dotnet.microsoft.com/download/dotnet/8.0)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot -Parent)
dotnet test tests/Nexus.Tests/Nexus.Tests.csproj -c Release
dotnet publish src/Nexus.App/Nexus.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish
New-Item -ItemType Directory -Force dist/NexusAI-portatil | Out-Null
Copy-Item publish/NexusAI.exe dist/NexusAI-portatil/
New-Item dist/NexusAI-portatil/portable.flag -ItemType File -Force | Out-Null
Write-Host "Pronto: publish\NexusAI.exe e dist\NexusAI-portatil\"
Write-Host "Instalador (opcional): instale o Inno Setup 6 e rode: ISCC installer\nexus.iss"
