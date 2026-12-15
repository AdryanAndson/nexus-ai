; Instalador do NEXUS AI (Inno Setup 6). Compile com: ISCC installer\nexus.iss (depois de publicar em ..\publish)
[Setup]
AppId={{8C2E7B51-4F3A-4C1E-9D7A-6B0F2A1E5C33}
AppName=NEXUS AI
AppVersion=1.0.0
AppPublisher=NEXUS AI
DefaultDirName={autopf}\NEXUS AI
DefaultGroupName=NEXUS AI
OutputDir=Output
OutputBaseFilename=NexusAI-Setup
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UninstallDisplayName=NEXUS AI
UninstallDisplayIcon={app}\NexusAI.exe
MinVersion=10.0.17763

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Files]
Source: "..\publish\NexusAI.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{group}\NEXUS AI"; Filename: "{app}\NexusAI.exe"
Name: "{group}\Manual de uso"; Filename: "{app}\docs\MANUAL_USO.md"
Name: "{autodesktop}\NEXUS AI"; Filename: "{app}\NexusAI.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NexusAI.exe"; Description: "Abrir o NEXUS AI"; Flags: nowait postinstall skipifsilent

; O instalador NÃO cria inicialização automática com o Windows (só o usuário ativa, nas Configurações).
; Os dados do usuário em %LOCALAPPDATA%\NexusAI NÃO são apagados na desinstalação.
