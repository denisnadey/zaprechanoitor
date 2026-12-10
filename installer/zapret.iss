; Inno Setup script for Запрещатороинатор.
; Build: iscc /DSourceDir=..\publish /DAppVersion=0.2.0 zapret.iss

#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef AppVersion
  #define AppVersion "0.2.0"
#endif

[Setup]
AppId={{6F0C3A55-7A1E-4B8E-9D3A-2B7F5A0C9E10}
AppName=Запрещатороинатор
AppVersion={#AppVersion}
AppPublisher=Zapretoinator
DefaultDirName={autopf}\Zapretoinator
DefaultGroupName=Запрещатороинатор
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=Zapretoinator-Setup-{#AppVersion}
OutputDir=..\out
SetupIconFile=..\src\Zapret.App\Assets\badger.ico
UninstallDisplayIcon={app}\Zapret.App.exe
Compression=lzma2/ultra64
LZMADictionarySize=131072
LZMAUseSeparateProcess=yes
LZMANumFastBytes=273
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
; order matters: similar files next to each other let solid LZMA store the shared .NET runtime once
Source: "{#SourceDir}\Zapret.Service.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\zapretctl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Zapret.App.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\Запрещатороинатор"; Filename: "{app}\Zapret.App.exe"
Name: "{autodesktop}\Запрещатороинатор"; Filename: "{app}\Zapret.App.exe"

[Registry]
; Explorer right-click menu on .exe and shortcuts
Root: HKLM; Subkey: "Software\Classes\exefile\shell\Zapretoinator"; ValueType: string; ValueName: ""; ValueData: "Запретить интернет (барсук)"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\exefile\shell\Zapretoinator"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\Zapret.App.exe"
Root: HKLM; Subkey: "Software\Classes\exefile\shell\Zapretoinator\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Zapret.App.exe"" --block ""%1"""
Root: HKLM; Subkey: "Software\Classes\lnkfile\shell\Zapretoinator"; ValueType: string; ValueName: ""; ValueData: "Запретить интернет (барсук)"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\lnkfile\shell\Zapretoinator"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\Zapret.App.exe"
Root: HKLM; Subkey: "Software\Classes\lnkfile\shell\Zapretoinator\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Zapret.App.exe"" --block ""%1"""
; tray icon at logon
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Zapretoinator"; ValueData: """{app}\Zapret.App.exe"" --tray"; Flags: uninsdeletevalue

[Run]
Filename: "{sys}\sc.exe"; Parameters: "create ZapretSvc binPath= ""{app}\Zapret.Service.exe"" start= auto DisplayName= ""Zapretoinator"""; Flags: runhidden waituntilterminated; StatusMsg: "Барсук заступает на пост..."
Filename: "{sys}\sc.exe"; Parameters: "description ZapretSvc ""Запрещатороинатор: отрезает выбранные программы от интернета"""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure ZapretSvc reset= 86400 actions= restart/2000/restart/5000/restart/10000"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start ZapretSvc"; Flags: runhidden waituntilterminated
Filename: "{app}\Zapret.App.exe"; Description: "Открыть Запрещатороинатор"; Flags: postinstall nowait skipifsilent

[Code]
var
  CleanupAnswered: Boolean;
  CleanupWanted: Boolean;

function RunHidden(const FileName, Params: String): Integer;
var
  Code: Integer;
begin
  if not Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Code := -1;
  Log(Format('exec %s %s -> %d', [FileName, Params, Code]));
  Result := Code;
end;

procedure WaitServiceStopped();
var
  I, Code: Integer;
begin
  { sc query exits 1060 when the service does not exist; poll until STOPPED via sc query + findstr }
  for I := 1 to 40 do
  begin
    Exec(ExpandConstant('{cmd}'), '/C sc query ZapretSvc | findstr /C:"STOPPED" >nul', '', SW_HIDE, ewWaitUntilTerminated, Code);
    if Code = 0 then Exit;
    Exec(ExpandConstant('{cmd}'), '/C sc query ZapretSvc >nul', '', SW_HIDE, ewWaitUntilTerminated, Code);
    if Code <> 0 then Exit;
    Sleep(250);
  end;
end;

function ShouldCleanup(): Boolean;
begin
  if not CleanupAnswered then
  begin
    CleanupAnswered := True;
    if UninstallSilent then
      CleanupWanted := True
    else
      CleanupWanted := MsgBox('Снять все блокировки? Если ответить «Нет», запрещённые программы останутся без интернета и после удаления.', mbConfirmation, MB_YESNO or MB_DEFBUTTON1) = IDYES;
  end;
  Result := CleanupWanted;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RunHidden(ExpandConstant('{sys}\sc.exe'), 'stop ZapretSvc');
    RunHidden(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Zapret.App.exe');
    WaitServiceStopped();
    if ShouldCleanup() then
    begin
      if RunHidden(ExpandConstant('{app}\Zapret.Service.exe'), '--cleanup') <> 0 then
        Log('cleanup reported an error');
    end;
    RunHidden(ExpandConstant('{sys}\sc.exe'), 'delete ZapretSvc');
  end;
end;

procedure StopOldService();
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop ZapretSvc', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Zapret.App.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(1500);
  Exec(ExpandConstant('{sys}\sc.exe'), 'delete ZapretSvc', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopOldService();
  Result := '';
end;
