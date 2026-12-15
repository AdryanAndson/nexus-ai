# Manual de instalação

## Opção A — baixar pronto (recomendado)
1. Envie esta pasta para um repositório no GitHub (veja `PUBLICAR_GITHUB.bat`).
2. Aba **Actions** → workflow **build-windows** → aguarde ficar verde (~5–8 min).
3. Abra a execução e baixe em **Artifacts**: `NexusAI-Setup` (instalador), `NexusAI-portatil` (zip) ou `NexusAI-exe`.
4. Se o SmartScreen avisar "editor desconhecido": o `.exe` não é assinado digitalmente; **Mais informações → Executar assim mesmo**.

## Opção B — compilar no seu Windows
1. Instale o **.NET 8 SDK**.
2. No PowerShell, na pasta do projeto: `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`
3. Resultado: `publish\NexusAI.exe` e `dist\NexusAI-portatil\`.

## Espaço e requisitos
Windows 10/11 64 bits. O `.exe` autocontido ocupa ~150 MB (não exige instalar o .NET). Os dados ficam em
`%LOCALAPPDATA%\NexusAI` (ou na pasta `data` ao lado do `.exe` na versão portátil, que é ativada pelo arquivo `portable.flag`).

## Desinstalar
Painel de Controle → Aplicativos (instalador) ou apague a pasta (portátil). Seus dados **não** são apagados automaticamente.
