; Instalador per-user del add-in COM SE_HardwareInserter.
; Requiere Inno Setup 6.7.3 y un build Release x64 previo:
;   dotnet restore SE_HardwareInserter.slnx
;   dotnet build src\SE_HardwareInserter.AddIn\SE_HardwareInserter.AddIn.csproj -c Release -p:Platform=x64 --no-restore
;   ISCC.exe /DMyAppVersion=1.0.2 installer\SE_HardwareInserter.iss

#if VER < EncodeVer(6, 7, 3)
  #error Este instalador requiere Inno Setup 6.7.3 o posterior.
#endif

#ifndef MyAppVersion
  #define MyAppVersion "1.0.6"
#endif

#ifndef BuildOutputDir
  #define BuildOutputDir "..\src\SE_HardwareInserter.AddIn\bin\x64\Release\net48"
#endif

#define MyAppName "SE_HardwareInserter"
#define MyAppPublisher "Gabriel Spoleto"
#define MyAppId "{{7B7C6B2E-9C7D-4B2E-9E2B-6F5F6F5A1B3B}"
#define MyAppIdText "{7B7C6B2E-9C7D-4B2E-9E2B-6F5F6F5A1B3B}"
#define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppIdText}_is1"
#define AddInDll "SE_HardwareInserter.AddIn.dll"
#define AddInClass "SE_HardwareInserter.AddIn.SE_HardwareInserterAddIn"
#define AddInAssembly "SE_HardwareInserter.AddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"
#define AddInClsid "{{DC87125A-6DBF-43A5-968B-2578CCBFC158}"
#define AddInClsidText "{DC87125A-6DBF-43A5-968B-2578CCBFC158}"
#define ManagedCategory "{{62C8FE65-4EBB-45E7-B440-6E39B2CDBF29}"
; Solid Edge enumera sus add-ins por estas categorías COM; sin ellas no carga el CLSID.
#define SolidEdgeAddInCategory "{{26B1D2D1-2B03-11D2-B589-080036E8B802}"
#define SolidEdgeAddInCategoryText "{26B1D2D1-2B03-11D2-B589-080036E8B802}"
#define AssemblyEnvironmentCategory "{{26618395-09D6-11D1-BA07-080036230602}"
#define AssemblyEnvironmentCategoryText "{26618395-09D6-11D1-BA07-080036230602}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\{#MyAppName}
UsePreviousAppDir=no
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=no
RestartApplications=no
OutputDir=Output
OutputBaseFilename=SE_HardwareInserterSetup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; Generado por dev\New-IconImages.ps1; la DLL lleva el mismo icono para la entrada de desinstalación.
SetupIconFile=..\src\SE_HardwareInserter.AddIn\Resources\Icons\SE_HardwareInserter.ico
UninstallDisplayIcon={app}\{#AddInDll}
DisableFinishedPage=no
; Deja siempre un log en %TEMP% ("Setup Log *.txt") para diagnosticar sin reinstalar.
SetupLogging=yes
; Una sola instalación a la vez: el aviso de actualización puede arrancar el instalador más de una vez.
SetupMutex=SE_HardwareInserterSetup

; El add-in muestra su interfaz en el idioma elegido aquí: lee «Inno Setup: Language» de la clave de
; desinstalación (InstallerLanguage en Core), con estos mismos nombres. Un idioma nuevo necesita
; también sus textos en el add-in. Inno Setup no trae malayo: Languages\Malay.isl es nuestra
; traducción de Default.isl 6.7.3; al subir de versión de Inno, revisa los mensajes nuevos.
[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "dutch"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "malay"; MessagesFile: "Languages\Malay.isl"

[CustomMessages]
english.SolidEdgeOpenInstall=Solid Edge is open or still closing. Save your work, close it and click Retry to install or update SE_HardwareInserter.
spanish.SolidEdgeOpenInstall=Solid Edge está abierto o todavía se está cerrando. Guarde su trabajo, ciérrelo y pulse Reintentar para instalar o actualizar SE_HardwareInserter.
dutch.SolidEdgeOpenInstall=Solid Edge is geopend of wordt nog afgesloten. Sla uw werk op, sluit het en klik op Opnieuw om SE_HardwareInserter te installeren of bij te werken.
malay.SolidEdgeOpenInstall=Solid Edge masih terbuka atau sedang ditutup. Simpan kerja anda, tutupnya dan klik Cuba Semula untuk memasang atau mengemas kini SE_HardwareInserter.
english.SolidEdgeOpenUninstall=Solid Edge is open or still closing. Save your work, close it and click Retry to uninstall SE_HardwareInserter.
spanish.SolidEdgeOpenUninstall=Solid Edge está abierto o todavía se está cerrando. Guarde su trabajo, ciérrelo y pulse Reintentar para desinstalar SE_HardwareInserter.
dutch.SolidEdgeOpenUninstall=Solid Edge is geopend of wordt nog afgesloten. Sla uw werk op, sluit het en klik op Opnieuw om SE_HardwareInserter te verwijderen.
malay.SolidEdgeOpenUninstall=Solid Edge masih terbuka atau sedang ditutup. Simpan kerja anda, tutupnya dan klik Cuba Semula untuk menyahpasang SE_HardwareInserter.
english.PreviousInstallUnknown=A previous installation with the same AppId exists in an unrecognized location. Uninstall it manually before continuing.
spanish.PreviousInstallUnknown=Existe una instalación previa con el mismo AppId en una ubicación no reconocida. Desinstálela manualmente antes de continuar.
dutch.PreviousInstallUnknown=Er bestaat een eerdere installatie met dezelfde AppId op een onbekende locatie. Verwijder deze handmatig voordat u doorgaat.
malay.PreviousInstallUnknown=Terdapat pemasangan terdahulu dengan AppId yang sama di lokasi yang tidak dikenali. Nyahpasangnya secara manual sebelum meneruskan.
english.CodeBaseFailed=The CodeBase URI could not be computed by the 64-bit helper.
spanish.CodeBaseFailed=No se pudo calcular el CodeBase URI mediante el helper de 64 bits.
dutch.CodeBaseFailed=De CodeBase-URI kon niet worden berekend door de 64-bits helper.
malay.CodeBaseFailed=URI CodeBase tidak dapat dikira oleh pembantu 64-bit.
english.CodeBaseInvalid=The helper returned an invalid CodeBase URI.
spanish.CodeBaseInvalid=El helper devolvió un CodeBase URI no válido.
dutch.CodeBaseInvalid=De helper gaf een ongeldige CodeBase-URI terug.
malay.CodeBaseInvalid=Pembantu memulangkan URI CodeBase yang tidak sah.
english.CodeBaseEmpty=The helper returned an empty CodeBase URI.
spanish.CodeBaseEmpty=El helper devolvió un CodeBase URI vacío.
dutch.CodeBaseEmpty=De helper gaf een lege CodeBase-URI terug.
malay.CodeBaseEmpty=Pembantu memulangkan URI CodeBase yang kosong.
english.ActivationFailed=The installed add-in could not be activated through its CLSID. An antivirus or a policy may be blocking per-user COM registration. Details in the installation log (Setup Log*.txt in the TEMP folder).
spanish.ActivationFailed=El add-in instalado no pudo activarse mediante su CLSID. Puede que un antivirus o una directiva bloquee el registro COM por usuario. Detalles en el log de instalación (Setup Log*.txt en la carpeta TEMP).
dutch.ActivationFailed=De geïnstalleerde invoegtoepassing kon niet via haar CLSID worden geactiveerd. Mogelijk blokkeert een antivirusprogramma of een beleid de COM-registratie per gebruiker. Details in het installatielogboek (Setup Log*.txt in de map TEMP).
malay.ActivationFailed=Add-in yang dipasang tidak dapat diaktifkan melalui CLSIDnya. Antivirus atau dasar mungkin menyekat pendaftaran COM bagi setiap pengguna. Butiran dalam log pemasangan (Setup Log*.txt dalam folder TEMP).

[Files]
Source: "{#BuildOutputDir}\SE_HardwareInserter.AddIn.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildOutputDir}\SE_HardwareInserter.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildOutputDir}\SE_HardwareInserter.SolidEdge.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildOutputDir}\Interop.SolidEdge.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dev\installer-helper.ps1"; Flags: dontcopy

; Contrato COM per-user equivalente al golden de RegAsm /regfile.
[Registry]
Root: HKCU64; Subkey: "Software\Classes\SE_HardwareInserter.AddIn"; ValueType: string; ValueName: ""; ValueData: "{#AddInClass}"; Flags: uninsdeletekey
Root: HKCU64; Subkey: "Software\Classes\SE_HardwareInserter.AddIn\CLSID"; ValueType: string; ValueName: ""; ValueData: "{#AddInClsid}"
Root: HKCU64; Subkey: "Software\Classes\HardwareInserter.AddIn"; ValueType: string; ValueName: ""; ValueData: "{#AddInClass}"; Flags: uninsdeletekey
Root: HKCU64; Subkey: "Software\Classes\HardwareInserter.AddIn\CLSID"; ValueType: string; ValueName: ""; ValueData: "{#AddInClsid}"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}"; ValueType: string; ValueName: ""; ValueData: "{#AddInClass}"; Flags: uninsdeletekey
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32"; ValueType: string; ValueName: ""; ValueData: "mscoree.dll"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Both"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32"; ValueType: string; ValueName: "Class"; ValueData: "{#AddInClass}"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32"; ValueType: string; ValueName: "Assembly"; ValueData: "{#AddInAssembly}"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32"; ValueType: string; ValueName: "RuntimeVersion"; ValueData: "v4.0.30319"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32"; ValueType: string; ValueName: "CodeBase"; ValueData: "{code:GetAddInCodeBase}"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32\1.0.0.0"; ValueType: string; ValueName: ""; ValueData: "mscoree.dll"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32\1.0.0.0"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Both"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32\1.0.0.0"; ValueType: string; ValueName: "Class"; ValueData: "{#AddInClass}"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32\1.0.0.0"; ValueType: string; ValueName: "Assembly"; ValueData: "{#AddInAssembly}"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32\1.0.0.0"; ValueType: string; ValueName: "RuntimeVersion"; ValueData: "v4.0.30319"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\InprocServer32\1.0.0.0"; ValueType: string; ValueName: "CodeBase"; ValueData: "{code:GetAddInCodeBase}"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\ProgId"; ValueType: string; ValueName: ""; ValueData: "SE_HardwareInserter.AddIn"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\Implemented Categories\{#ManagedCategory}"; ValueType: none
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}"; ValueType: dword; ValueName: "AutoConnect"; ValueData: "1"
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\Implemented Categories\{#SolidEdgeAddInCategory}"; ValueType: none
Root: HKCU64; Subkey: "Software\Classes\CLSID\{#AddInClsid}\Environment Categories\{#AssemblyEnvironmentCategory}"; ValueType: none
Root: HKCU64; Subkey: "Software\Solid Edge\Add-Ins\{#AddInClsid}"; ValueType: string; ValueName: "Description"; ValueData: "SE_HardwareInserter: inserts fasteners and anchors from a local library."; Flags: uninsdeletekey
Root: HKCU64; Subkey: "Software\Solid Edge\Add-Ins\{#AddInClsid}"; ValueType: string; ValueName: "Summary"; ValueData: "Add-in for automatic hardware insertion in Solid Edge assemblies."
Root: HKCU64; Subkey: "Software\Solid Edge\Add-Ins\{#AddInClsid}"; ValueType: dword; ValueName: "Visible"; ValueData: "1"

[Code]
var
  CachedCodeBase: String;

function IsSolidEdgeRunning(): Boolean;
var
  SolidEdgeApplication: Variant;
begin
  Result := False;
  try
    SolidEdgeApplication := GetActiveOleObject('SolidEdge.Application');
    Result := True;
  except
    Result := False;
  end;
end;

{ Solid Edge tarda en terminar tras cerrar su ventana y entretanto no aparece en la ROT pero
  sigue bloqueando las DLL del add-in: se busca también el proceso. Si WMI falla, solo cuenta la ROT. }
function IsSolidEdgeProcessRunning(): Boolean;
var
  Locator: Variant;
  Service: Variant;
  Processes: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Processes := Service.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''Edge.exe''');
    Result := Processes.Count > 0;
  except
    Log('WMI process query failed: ' + GetExceptionMessage);
    Result := False;
  end;
end;

function ConfirmSolidEdgeClosed(const MessageText: String): Boolean;
begin
  Result := True;
  while IsSolidEdgeRunning() or IsSolidEdgeProcessRunning() do
  begin
    if SuppressibleMsgBox(
        MessageText,
        mbError,
        MB_RETRYCANCEL,
        IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function HasCommandLineSwitch(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
    begin
      Result := True;
      Exit;
    end;
end;

{ /WAITFORSOLIDEDGE: lo usa el aviso de actualización del add-in, que arranca el instalador con
  Solid Edge abierto y sus DLL cargadas. En vez de preguntar, espera a que Solid Edge termine (como
  mucho 7 días) y deja unos segundos para que libere las DLL. }
function WaitForSolidEdgeToClose(): Boolean;
var
  Waited: Integer;
begin
  Waited := 0;
  while IsSolidEdgeRunning() or IsSolidEdgeProcessRunning() do
  begin
    if Waited >= 7 * 24 * 60 * 12 then
    begin
      Log('Solid Edge sigue abierto tras 7 días; no se instala.');
      Result := False;
      Exit;
    end;
    Sleep(5000);
    Waited := Waited + 1;
  end;
  Log(Format('Solid Edge cerrado tras %d comprobaciones de 5 s.', [Waited]));
  Sleep(3000);
  Result := True;
end;

function ExtractUninstallerPath(CommandLine: String): String;
var
  ClosingQuote: Integer;
begin
  CommandLine := Trim(CommandLine);
  Result := CommandLine;
  if (Length(CommandLine) > 0) and (CommandLine[1] = '"') then
  begin
    Delete(CommandLine, 1, 1);
    ClosingQuote := Pos('"', CommandLine);
    if ClosingQuote = 0 then
      Result := ''
    else
      Result := Copy(CommandLine, 1, ClosingQuote - 1);
  end;
end;

function HandlePreviousSameAppId(): Boolean;
var
  CommandLine: String;
  UninstallerPath: String;
  CurrentUninstaller: String;
  LegacyUninstaller: String;
  ResultCode: Integer;
begin
  Result := True;
  if not RegQueryStringValue(HKCU64, '{#UninstallKey}', 'UninstallString', CommandLine) then
    Exit;

  UninstallerPath := ExtractUninstallerPath(CommandLine);
  CurrentUninstaller := ExpandConstant('{localappdata}\SE_HardwareInserter\unins000.exe');
  LegacyUninstaller := ExpandConstant('{localappdata}\HardwareInserter\unins000.exe');
  if CompareText(UninstallerPath, CurrentUninstaller) = 0 then
    Exit;

  if (CompareText(UninstallerPath, LegacyUninstaller) <> 0) or
     (not FileExists(LegacyUninstaller)) then
  begin
    Log('Ambiguous previous uninstall command: ' + CommandLine);
    SuppressibleMsgBox(
      CustomMessage('PreviousInstallUnknown'),
      mbError,
      MB_OK,
      IDOK);
    Result := False;
    Exit;
  end;

  ResultCode := -1;
  Result := Exec(
    LegacyUninstaller,
    '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode) and (ResultCode = 0);
  if Result and RegKeyExists(HKCU64, '{#UninstallKey}') then
    Result := False;
  if not Result then
    Log(Format('Legacy uninstaller failed with exit code %d.', [ResultCode]));
end;

function InitializeSetup(): Boolean;
begin
  if HasCommandLineSwitch('/WAITFORSOLIDEDGE') then
    Result := WaitForSolidEdgeToClose()
  else
    Result := ConfirmSolidEdgeClosed(CustomMessage('SolidEdgeOpenInstall'));
  if Result then
    Result := HandlePreviousSameAppId();
end;

function InitializeUninstall(): Boolean;
begin
  Result := ConfirmSolidEdgeClosed(CustomMessage('SolidEdgeOpenUninstall'));
end;

function GetAddInCodeBase(Param: String): String;
var
  HelperPath: String;
  OutputPath: String;
  Parameters: String;
  ResultCode: Integer;
  Lines: TStringList;
begin
  if CachedCodeBase <> '' then
  begin
    Result := CachedCodeBase;
    Exit;
  end;

  HelperPath := ExpandConstant('{tmp}\installer-helper.ps1');
  if not FileExists(HelperPath) then
    ExtractTemporaryFile('installer-helper.ps1');
  OutputPath := ExpandConstant('{tmp}\se-hardware-inserter-codebase.txt');
  DeleteFile(OutputPath);
  Parameters :=
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ' +
    AddQuotes(HelperPath) + ' -AssemblyPath ' +
    AddQuotes(ExpandConstant('{app}\{#AddInDll}')) + ' -OutputPath ' +
    AddQuotes(OutputPath);
  ResultCode := -1;
  if not Exec(
      ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'),
      Parameters,
      '',
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode) or (ResultCode <> 0) then
    RaiseException(CustomMessage('CodeBaseFailed'));

  Lines := TStringList.Create;
  try
    Lines.LoadFromFile(OutputPath);
    if Lines.Count <> 1 then
      RaiseException(CustomMessage('CodeBaseInvalid'));
    CachedCodeBase := Trim(Lines[0]);
    if CachedCodeBase = '' then
      RaiseException(CustomMessage('CodeBaseEmpty'));
  finally
    Lines.Free;
    DeleteFile(OutputPath);
  end;
  Result := CachedCodeBase;
end;

function RegistryStringEquals(const KeyName: String; const ValueName: String;
  const Expected: String): Boolean;
var
  Value: String;
begin
  Value := '';
  Result := RegQueryStringValue(HKCU64, KeyName, ValueName, Value) and
    (Value = Expected);
  if not Result then
    Log('Registry readback mismatch: ' + KeyName + ' :: ' + ValueName +
      ' read="' + Value + '" expected="' + Expected + '"');
end;

function RegistryDwordEquals(const KeyName: String; const ValueName: String;
  Expected: Cardinal): Boolean;
var
  Visible: Cardinal;
begin
  Result := RegQueryDWordValue(HKCU64, KeyName, ValueName, Visible) and
    (Visible = Expected);
  if not Result then
    Log('Registry readback mismatch: ' + KeyName + ' :: ' + ValueName);
end;

function RegistrationReadbackIsValid(): Boolean;
var
  InprocPath: String;
  VersionedInprocPath: String;
  ClsidPath: String;
  SolidEdgePath: String;
begin
  ClsidPath := 'Software\Classes\CLSID\{#AddInClsidText}';
  InprocPath := ClsidPath + '\InprocServer32';
  VersionedInprocPath := InprocPath + '\1.0.0.0';
  SolidEdgePath := 'Software\Solid Edge\Add-Ins\{#AddInClsidText}';
  Result :=
    RegistryStringEquals('Software\Classes\SE_HardwareInserter.AddIn', '', '{#AddInClass}') and
    RegistryStringEquals('Software\Classes\SE_HardwareInserter.AddIn\CLSID', '', '{#AddInClsidText}') and
    RegistryStringEquals('Software\Classes\HardwareInserter.AddIn', '', '{#AddInClass}') and
    RegistryStringEquals('Software\Classes\HardwareInserter.AddIn\CLSID', '', '{#AddInClsidText}') and
    RegistryStringEquals(ClsidPath, '', '{#AddInClass}') and
    RegistryStringEquals(InprocPath, '', 'mscoree.dll') and
    RegistryStringEquals(InprocPath, 'ThreadingModel', 'Both') and
    RegistryStringEquals(InprocPath, 'Class', '{#AddInClass}') and
    RegistryStringEquals(InprocPath, 'Assembly', '{#AddInAssembly}') and
    RegistryStringEquals(InprocPath, 'RuntimeVersion', 'v4.0.30319') and
    RegistryStringEquals(InprocPath, 'CodeBase', GetAddInCodeBase('')) and
    RegistryStringEquals(VersionedInprocPath, '', 'mscoree.dll') and
    RegistryStringEquals(VersionedInprocPath, 'ThreadingModel', 'Both') and
    RegistryStringEquals(VersionedInprocPath, 'Class', '{#AddInClass}') and
    RegistryStringEquals(VersionedInprocPath, 'Assembly', '{#AddInAssembly}') and
    RegistryStringEquals(VersionedInprocPath, 'RuntimeVersion', 'v4.0.30319') and
    RegistryStringEquals(VersionedInprocPath, 'CodeBase', GetAddInCodeBase('')) and
    RegistryStringEquals(ClsidPath + '\ProgId', '', 'SE_HardwareInserter.AddIn') and
    RegKeyExists(HKCU64, ClsidPath + '\Implemented Categories\{#ManagedCategory}') and
    RegistryDwordEquals(ClsidPath, 'AutoConnect', 1) and
    RegKeyExists(HKCU64, ClsidPath + '\Implemented Categories\{#SolidEdgeAddInCategoryText}') and
    RegKeyExists(HKCU64, ClsidPath + '\Environment Categories\{#AssemblyEnvironmentCategoryText}') and
    RegistryStringEquals(SolidEdgePath, 'Description',
      'SE_HardwareInserter: inserts fasteners and anchors from a local library.') and
    RegistryStringEquals(SolidEdgePath, 'Summary',
      'Add-in for automatic hardware insertion in Solid Edge assemblies.') and
    RegistryDwordEquals(SolidEdgePath, 'Visible', 1);
end;

function CanActivateRegisteredAddIn(): Boolean;
var
  HelperPath: String;
  Parameters: String;
  ResultCode: Integer;
begin
  HelperPath := ExpandConstant('{tmp}\installer-helper.ps1');
  if not FileExists(HelperPath) then
    ExtractTemporaryFile('installer-helper.ps1');
  Parameters :=
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ' +
    AddQuotes(HelperPath) + ' -Activate -Clsid ' + AddQuotes('{#AddInClsidText}');
  ResultCode := -1;
  Result := Exec(
    ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'),
    Parameters,
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode) and (ResultCode = 0);
  if not Result then
    Log(Format('64-bit COM activation helper failed with exit code %d.', [ResultCode]));
end;

procedure RemoveKnownLegacyFiles();
var
  LegacyDirectory: String;
begin
  LegacyDirectory := ExpandConstant('{localappdata}\HardwareInserter');
  DeleteFile(LegacyDirectory + '\HardwareInserter.AddIn.dll');
  DeleteFile(LegacyDirectory + '\HardwareInserter.Core.dll');
  DeleteFile(LegacyDirectory + '\HardwareInserter.SolidEdge.dll');
  DeleteFile(LegacyDirectory + '\Interop.SolidEdge.dll');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then
    Exit;

  { La relectura solo informa: en algunos equipos difiere un valor sin impedir la carga. Lo que
    decide es la activación real por CLSID, la misma vía que usa Solid Edge. }
  if not RegistrationReadbackIsValid() then
    Log('Registry readback differs from the expected contract; checking COM activation.');
  if not CanActivateRegisteredAddIn() then
    RaiseException(CustomMessage('ActivationFailed'));

  { Solo después de activar la versión nueva se retiran binarios legacy conocidos. }
  RemoveKnownLegacyFiles();
end;
