[Setup]
AppName=NEXUS AI
AppVersion=0.2.0
AppPublisher=NEXUS AI
DefaultDirName={autopf}\NEXUS AI
DefaultGroupName=NEXUS AI
OutputDir=Output
OutputBaseFilename=NexusAI-Setup
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UninstallDisplayName=NEXUS AI

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Files]
Source: "..\publish\NexusAI.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{group}\NEXUS AI"; Filename: "{app}\NexusAI.exe"
Name: "{autodesktop}\NEXUS AI"; Filename: "{app}\NexusAI.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Run]
Filename: "{app}\NexusAI.exe"; Description: "Abrir NEXUS AI"; Flags: nowait postinstall skipifsilent

; Sem entrada de inicialização com o Windows: a IA nunca inicia sozinha.
; Os dados do usuário (%LOCALAPPDATA%\NexusAI) NÃO são apagados na desinstalação.
