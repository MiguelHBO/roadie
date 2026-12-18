; Instalador do Roadie (Inno Setup 6). Não compile direto: use build\installer.ps1, que publica o app antes
; e passa a versão e a pasta publicada (/DAppVersion=... /DSourceDir=...).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error Passe /DSourceDir=<pasta publicada do Roadie>
#endif

[Setup]
; O AppId identifica o Roadie no Windows: não mude, senão as atualizações viram uma segunda instalação.
AppId={{03960008-6CCC-4D85-B6BB-21CA95C27026}
AppName=Roadie
AppVersion={#AppVersion}
AppVerName=Roadie {#AppVersion}
AppPublisher=Roadie
AppComments=Launcher de músicas para o YARG
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Instalador do Roadie
; Instala só para o usuário atual (sem pedir administrador), em %LOCALAPPDATA%\Programs\Roadie.
; Sem perguntas extras para quem não é técnico; para instalar para todos os usuários, rode com /ALLUSERS.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
DefaultDirName={autopf}\Roadie
DefaultGroupName=Roadie
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\..\src\Roadie.App\Assets\roadie.ico
UninstallDisplayIcon={app}\Roadie.exe
UninstallDisplayName=Roadie
OutputDir=..\..\dist
OutputBaseFilename=Roadie-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
; Fecha o Roadie se ele estiver aberto durante a instalação ou a desinstalação.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[CustomMessages]
pt.OpenRoadie=Abrir o Roadie agora
pt.OpenManual=Manual do Roadie
pt.WebView2Missing=A Loja do Roadie precisa do Microsoft Edge WebView2 Runtime, que não foi encontrado neste computador.%n%nQuer abrir a página da Microsoft para baixá-lo agora? (É gratuito e leva um minuto.)

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Roadie"; Filename: "{app}\Roadie.exe"
Name: "{group}\{cm:OpenManual}"; Filename: "{app}\Manual do Roadie.pdf"; Check: FileExists(ExpandConstant('{app}\Manual do Roadie.pdf'))
Name: "{autodesktop}\Roadie"; Filename: "{app}\Roadie.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Roadie.exe"; Description: "{cm:OpenRoadie}"; Flags: nowait postinstall skipifsilent

[Code]
const
  WebView2Id = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function WebView2Version(Root: Integer; Key: String): String;
begin
  if not RegQueryStringValue(Root, Key, 'pv', Result) then
    Result := '';
end;

function HasWebView2: Boolean;
var
  V: String;
begin
  V := WebView2Version(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\' + WebView2Id);
  if (V = '') or (V = '0.0.0.0') then
    V := WebView2Version(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\' + WebView2Id);
  Result := (V <> '') and (V <> '0.0.0.0');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and not WizardSilent and not HasWebView2 then
    if MsgBox(CustomMessage('WebView2Missing'), mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://go.microsoft.com/fwlink/p/?LinkId=2124703', '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;
