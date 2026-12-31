; Instalador do RQ Route Optimizer. Independente: não inclui, altera nem baixa o jogo ou o WireGuard.
; Compilar com: ISCC.exe /DVersao=<versão> installer\RQRouteOptimizer.iss
#ifndef Versao
  #error Informe /DVersao=...
#endif
#define Nome "RQ Route Optimizer"
#define Origem "..\dist\portable"

[Setup]
AppId={{7C1B6E0D-52B4-4B7C-9C61-0E1D6A3F2B90}
AppName={#Nome}
AppVersion={#Versao}
AppVerName={#Nome} {#Versao}
AppPublisher=RQ Route Optimizer (projeto independente)
VersionInfoVersion=0.3.0.2
VersionInfoDescription=Instalador do RQ Route Optimizer (não assinado)
DefaultDirName={autopf}\RQRouteOptimizer
DefaultGroupName={#Nome}
DisableProgramGroupPage=yes
DisableWelcomePage=no
DisableDirPage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
SetupIconFile=..\src\RQRouteOptimizer.App\Assets\rq.ico
UninstallDisplayIcon={app}\RQRouteOptimizer.exe
WizardStyle=modern dynamic
Compression=lzma2/fast
SolidCompression=no
AppMutex=RQRouteOptimizer.Gui
CloseApplications=no
RestartApplications=no
ChangesAssociations=no
#ifdef TesteIsolado
; Variante para testar sem tocar no Registro nem nos atalhos do usuário. Não distribuir.
PrivilegesRequired=lowest
CreateUninstallRegKey=no
UsePreviousAppDir=no
UsePreviousTasks=no
UsePreviousLanguage=no
UsePreviousPrivileges=no
OutputDir=..\artifacts\instalador-teste
OutputBaseFilename=TESTE-ISOLADO-nao-distribuir
#else
; Por padrão instala para o computador (pasta protegida, pede UAC). O usuário pode escolher só para si.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
OutputDir=..\dist
OutputBaseFilename=RQRouteOptimizer-Setup-win-x64
#endif

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Messages]
WelcomeLabel2=Este programa instala o [name/ver].%n%nÉ um launcher complementar, de terceiros, sem vínculo oficial com o Royal Quest. O jogo, o WireGuard e a sua conexão não são alterados pela instalação.%n%nEste instalador não tem assinatura digital.

[Tasks]
Name: "launcher"; Description: "Criar atalho RQ Launcher na área de trabalho"; GroupDescription: "Atalhos:"
Name: "jogar"; Description: "Criar atalho Jogar com RQ na área de trabalho (abre a pré-verificação e o CMD)"; GroupDescription: "Atalhos:"

[Files]
Source: "{#Origem}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

#ifdef TesteIsolado
  #define Menu "{app}\atalhos-teste\menu"
  #define Mesa "{app}\atalhos-teste\mesa"
#else
  #define Menu "{group}"
  #define Mesa "{autodesktop}"
#endif
[Icons]
Name: "{#Menu}\RQ Launcher"; Filename: "{app}\RQRouteOptimizer.exe"; WorkingDir: "{app}"
Name: "{#Menu}\Jogar com RQ"; Filename: "{app}\RQRouteOptimizer.exe"; Parameters: "--play"; WorkingDir: "{app}"
Name: "{#Mesa}\RQ Launcher"; Filename: "{app}\RQRouteOptimizer.exe"; WorkingDir: "{app}"; Tasks: launcher
Name: "{#Mesa}\Jogar com RQ"; Filename: "{app}\RQRouteOptimizer.exe"; Parameters: "--play"; WorkingDir: "{app}"; Tasks: jogar

[Run]
Filename: "{app}\RQRouteOptimizer.exe"; Description: "Abrir RQ Launcher ao concluir"; Flags: postinstall nowait skipifsilent unchecked runasoriginaluser

[Code]
const
  CodigoSessaoAtiva = 4;
  CodigoPendente = 5;

function Cli(Parametros: String): Integer;
var Codigo: Integer;
begin
  Result := 0;
  if FileExists(ExpandConstant('{app}\RQRouteOptimizer.Cli.exe')) then
    if Exec(ExpandConstant('{app}\RQRouteOptimizer.Cli.exe'), Parametros, '', SW_HIDE, ewWaitUntilTerminated, Codigo) then Result := Codigo
    else Result := CodigoPendente;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Codigo: Integer;
begin
  Result := '';
  Codigo := Cli('recover --check');
  if Codigo = CodigoSessaoAtiva then
    Result := 'Há uma sessão do RQ em andamento. Encerre a sessão e tente de novo.'
  else if Codigo = CodigoPendente then
    if SuppressibleMsgBox('A versão instalada tem uma restauração pendente. Restaurar agora, antes de atualizar?' + #13#10#13#10 + 'Se escolher Não, o registro fica guardado e o RQ oferece a restauração ao abrir.', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      if Cli('recover --all --yes') <> 0 then
        SuppressibleMsgBox('A restauração não terminou. O registro foi preservado e o RQ vai oferecer de novo ao abrir.', mbInformation, MB_OK, IDOK);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then Result := Result + MemoTasksInfo + NewLine + NewLine;
  Result := Result + 'WireGuard:' + NewLine + Space;
  if FileExists(ExpandConstant('{commonpf64}\WireGuard\wireguard.exe')) then
    Result := Result + 'Encontrado. Será usado como está, sem reinstalar nem alterar.'
  else
    Result := Result + 'Não encontrado. É opcional: o RQ funciona com a conexão atual. Site oficial: wireguard.com/install';
end;

function InitializeUninstall: Boolean;
var Codigo: Integer;
begin
  Result := True;
  Codigo := Cli('recover --check');
  if Codigo = CodigoSessaoAtiva then begin
    SuppressibleMsgBox('Há uma sessão do RQ em andamento. Encerre a sessão antes de desinstalar.', mbError, MB_OK, IDOK);
    Result := False;
  end else if Codigo = CodigoPendente then begin
    Result := False;
    if SuppressibleMsgBox('Há uma restauração pendente do RQ. Restaurar agora e continuar a desinstalação?', mbConfirmation, MB_YESNO, IDNO) = IDYES then begin
      Result := Cli('recover --all --yes') = 0;
      if not Result then
        Result := SuppressibleMsgBox('A restauração não terminou. Desinstalar mesmo assim? O registro continua guardado na pasta de dados do RQ.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    if not UninstallSilent then
      MsgBox('O RQ foi removido. Suas configurações, o histórico e os relatórios foram mantidos em:' + #13#10 + '%LocalAppData%\RQRouteOptimizer' + #13#10 + 'Documentos\RQRouteOptimizer' + #13#10#13#10 + 'Apague essas pastas se não quiser mais os dados.', mbInformation, MB_OK);
end;
