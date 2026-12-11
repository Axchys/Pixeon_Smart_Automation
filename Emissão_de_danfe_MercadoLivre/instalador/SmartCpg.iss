; Instalador do Smart CPG (Inno Setup 6 ou 7). Gerado pelo gerar_instalador.bat.
#ifndef MyVersion
  #define MyVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif

[Setup]
AppId={{8F3B2C1A-5D4E-4B6F-9A7C-2E1D0F3B4A55}
AppName=Smart CPG
AppVersion={#MyVersion}
AppVerName=Smart CPG {#MyVersion}
AppPublisher=Smart CPG
DefaultDirName={autopf}\SmartCpg
DefaultGroupName=Smart CPG
DisableProgramGroupPage=yes
; pasta fixa: a atualização apaga a pasta do programa antes de copiar, então não deixamos escolher outra
DisableDirPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809 (build 17763) ou mais novo: 21H2, 22H2, Windows 11 (mínimo do Windows App SDK)
MinVersion=10.0.17763
OutputDir=Output
OutputBaseFilename=SmartCpg_Setup_{#MyVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\SmartCpgApp.exe
UninstallDisplayName=Smart CPG
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; atualização: tira os arquivos da versão anterior (os dados ficam em Documentos\SmartCpg, não aqui)
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Smart CPG"; Filename: "{app}\SmartCpgApp.exe"
Name: "{autodesktop}\Smart CPG"; Filename: "{app}\SmartCpgApp.exe"; Tasks: desktopicon

[Run]
; abre como o usuário que instalou (não como administrador), para usar os Documentos dele
Filename: "{app}\SmartCpgApp.exe"; Description: "{cm:LaunchProgram,Smart CPG}"; Flags: nowait postinstall skipifsilent runasoriginaluser
