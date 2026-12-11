; Instalador do Painel de Filas (Inno Setup 6.3 ou mais novo).
; Não rode este arquivo direto: use o GERAR-INSTALADOR.bat, que compila o painel
; e passa a versão e a pasta publicada para cá.

#ifndef Versao
  #define Versao "1.0.0"
#endif
#ifndef PastaPublicada
  #define PastaPublicada "..\CoisasDaImagem\bin\Release\net8.0-windows10.0.19041.0\win-x64\publish"
#endif

#define Nome      "Painel de Filas"
#define Executavel "CoisasDaImagem.exe"

[Setup]
; AppId identifica o painel para sempre: NÃO mude, senão uma versão nova
; instala do lado da antiga em vez de atualizar.
AppId={{CE66DA43-280C-4B70-9032-D350BB1C7EB5}
AppName={#Nome}
AppVersion={#Versao}
AppVerName={#Nome} {#Versao}
AppPublisher=axchys
AppCopyright=© 2026 axchys. Todos os direitos reservados.
VersionInfoVersion={#Versao}
VersionInfoCompany=axchys
VersionInfoCopyright=© 2026 axchys

; Instala para todos (Arquivos de Programas) quando tem administrador. Sem
; administrador, deixa escolher instalar só para o usuário atual.
DefaultDirName={autopf}\Painel de Filas
DefaultGroupName={#Nome}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog

; O painel é 64 bits (publicado para win-x64).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

OutputDir=saida
OutputBaseFilename=PainelFilas-Setup-{#Versao}
SetupIconFile=..\CoisasDaImagem\Assets\PainelFilas.ico
UninstallDisplayIcon={app}\{#Executavel}
UninstallDisplayName={#Nome}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

; Se o painel estiver aberto durante uma atualização, fecha e reabre sozinho.
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
; Atalho na área de trabalho: já vem marcado.
Name: "areadetrabalho"; Description: "Criar atalho na área de trabalho"; GroupDescription: "Atalhos:"
; Para o PC da TV: abre o painel sozinho quando o Windows liga. Vem desmarcado.
Name: "iniciarcomwindows"; Description: "Abrir o painel automaticamente quando o Windows iniciar (recomendado no PC da TV)"; GroupDescription: "Atalhos:"; Flags: unchecked

[Files]
; Tudo o que o "publicar" gerou: o painel, o .NET e o Windows App SDK (autocontido).
Source: "{#PastaPublicada}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#Nome}"; Filename: "{app}\{#Executavel}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#Nome}"; Filename: "{app}\{#Executavel}"; WorkingDir: "{app}"; Tasks: areadetrabalho
Name: "{autostartup}\{#Nome}"; Filename: "{app}\{#Executavel}"; WorkingDir: "{app}"; Tasks: iniciarcomwindows

[Run]
Filename: "{app}\{#Executavel}"; Description: "Abrir o {#Nome} agora"; Flags: nowait postinstall skipifsilent

; Configuração, senha, marcações e log ficam em %LOCALAPPDATA%\PainelFilas e
; NÃO são apagados ao desinstalar: reinstalar mantém tudo como estava.
