#define MyAppName "Cleanuparr"
#define MyAppVersion GetEnv("APP_VERSION")
#define MyAppPublisher "Cleanuparr Team"
#define MyAppURL "https://github.com/Cleanuparr/Cleanuparr"
#define MyAppExeName "Cleanuparr.exe"
#define MyServiceName "Cleanuparr"

[Setup]
AppId={{E8B2C9D4-6F87-4E42-B5C3-29E121D4BDFF}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=LICENSE
OutputDir=.\installer
OutputBaseFilename=Cleanuparr_Setup
Compression=lzma
SolidCompression=yes
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64
DisableDirPage=no
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=Logo\favicon.ico
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "quicklaunchicon"; Description: "{cm:CreateQuickLaunchIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked; OnlyBelowVersion: 0,6.1
Name: "installservice"; Description: "Install as Windows Service (Recommended)"; GroupDescription: "Service Installation"; Flags: checkedonce

[Files]
Source: "dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "Logo\favicon.ico"; DestDir: "{app}"; Flags: ignoreversion

[Dirs]
Name: "{app}\config"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\favicon.ico"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{commondesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\favicon.ico"; Tasks: desktopicon

[Run]
; Open web interface
Filename: "http://localhost:11011"; Description: "Open Cleanuparr Web Interface"; Flags: postinstall shellexec nowait; Check: IsTaskSelected('installservice')

; Run directly (if not installed as service)
Filename: "{app}\{#MyAppExeName}"; Description: "Run {#MyAppName} Application"; Flags: nowait postinstall skipifsilent; Check: not IsTaskSelected('installservice')

[Code]
var
  DeleteUserData: Boolean;
  LogFileReady: Boolean;
  PendingLog: string;
  ConfigUserSid: string;
  ServiceStoppedForUpdate: Boolean;

// {app} only resolves once Setup knows the destination, so earlier lines wait in PendingLog
procedure FlushLog();
begin
  if (not LogFileReady) or (PendingLog = '') then
  begin
    Exit;
  end;

  // a failed write keeps the buffer, so the next logged line retries it
  if SaveStringToFile(ExpandConstant('{app}\cleanuparr-installer.log'), PendingLog, True) then
  begin
    PendingLog := '';
  end;
end;

procedure LogInstaller(const Msg: string);
begin
  PendingLog := PendingLog + '[' + GetDateTimeString('yyyy/mm/dd hh:nn:ss', '-', ':') + '] ' + Msg + #13#10;
  FlushLog();
end;

procedure EnableInstallerLog();
begin
  LogFileReady := True;
  FlushLog();
end;

function ServiceExists(ServiceName: string): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), 'query "' + ServiceName + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function IsServiceRunning(ServiceName: string): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
                 '-Command "if ((Get-Service -Name ''' + ServiceName + ''' -ErrorAction SilentlyContinue).Status -eq ''Running'') { exit 0 } else { exit 1 }"',
                 '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function WaitForServiceStop(ServiceName: string; TimeoutSeconds: Integer): Boolean;
var
  Counter: Integer;
begin
  Result := True;
  Counter := 0;
  
  while Counter < TimeoutSeconds do
  begin
    if not IsServiceRunning(ServiceName) then
      Exit;
    Sleep(1000);
    Counter := Counter + 1;
  end;
  
  Result := False;
end;

procedure StopAndDeleteService(const Name: string);
var
  ResultCode, i: Integer;
begin
  if not ServiceExists(Name) then
  begin
    LogInstaller('Service ' + Name + ' not present, nothing to remove');
    Exit;
  end;

  LogInstaller('Stopping service ' + Name);
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop "' + Name + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if not WaitForServiceStop(Name, 30) then
    LogInstaller('WARNING: service did not report STOPPED within 30s');

  LogInstaller('Force-killing the service process');
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /t /fi "SERVICES eq ' + Name + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  for i := 1 to 10 do
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'delete "' + Name + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if not ServiceExists(Name) then
    begin
      LogInstaller('Service ' + Name + ' deleted (attempt ' + IntToStr(i) + ')');
      Exit;
    end;
    Sleep(1000);
  end;
  LogInstaller('WARNING: service ' + Name + ' still present after 10 delete attempts (last sc delete ResultCode=' + IntToStr(ResultCode) + ')');
end;

function RunIcacls(const Params: string): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\icacls.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

// Script writes a SID to $f
function GetSidFromPowerShell(const Script: string): string;
var
  ResultCode, i: Integer;
  SidFile, QuotedSidFile, Sid: string;
  Content: AnsiString;
begin
  Result := '';
  SidFile := ExpandConstant('{tmp}\account-sid.txt');
  DeleteFile(SidFile);
  QuotedSidFile := SidFile;
  StringChangeEx(QuotedSidFile, '''', '''''', True);

  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
              '-NoProfile -Command "$ErrorActionPreference = ''Stop''; $f = ''' + QuotedSidFile + '''; ' + Script + '"',
              '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    Exit;
  end;

  if not LoadStringFromFile(SidFile, Content) then
  begin
    Exit;
  end;

  Sid := String(Content);
  if Pos('S-1-', Sid) <> 1 then
  begin
    Exit;
  end;

  for i := 1 to Length(Sid) do
  begin
    if Pos(Sid[i], 'S-0123456789') = 0 then
    begin
      Exit;
    end;
  end;

  Result := Sid;
end;

// Setup can run under another account than the desktop, so the owner of explorer.exe tells who uses it
function GetDesktopUserSid(): string;
begin
  Result := GetSidFromPowerShell(
    '$s = (Get-Process -Id $PID).SessionId; ' +
    '$e = Get-CimInstance Win32_Process -Filter \"Name=''explorer.exe'' AND SessionId=$s\" | Select-Object -First 1; ' +
    'if (-not $e) { exit 1 }; ' +
    '[IO.File]::WriteAllText($f, (Invoke-CimMethod -InputObject $e -MethodName GetOwnerSid).Sid)');
end;

// The name goes through a file, so PowerShell never parses it
function GetAccountSid(const Name: string): string;
var
  Lines: TArrayOfString;
begin
  Result := '';
  SetArrayLength(Lines, 1);
  Lines[0] := Name;
  if not SaveStringsToUTF8File(ExpandConstant('{tmp}\account-sid.txt.name'), Lines, False) then
  begin
    Exit;
  end;

  Result := GetSidFromPowerShell(
    '$n = [IO.File]::ReadAllText($f + ''.name'').Trim(); ' +
    'if ($n.StartsWith(''.\'')) { $n = $env:COMPUTERNAME + $n.Substring(1) }; ' +
    '[IO.File]::WriteAllText($f, ([Security.Principal.NTAccount]$n).Translate([Security.Principal.SecurityIdentifier]).Value)');
end;

// An upgrade keeps the account someone chose for the service
function GetServiceAccountSid(): string;
begin
  Result := GetSidFromPowerShell(
    '$n = (Get-CimInstance Win32_Service -Filter \"Name=''{#MyServiceName}''\").StartName; ' +
    'if ($n -eq ''LocalSystem'') { $n = ''NT AUTHORITY\SYSTEM'' }; ' +
    'if ($n.StartsWith(''.\'')) { $n = $env:COMPUTERNAME + $n.Substring(1) }; ' +
    '[IO.File]::WriteAllText($f, ([Security.Principal.NTAccount]$n).Translate([Security.Principal.SecurityIdentifier]).Value)');
end;

// Links are skipped, their targets are not ours
procedure InheritPermissions(const Folder, SkippedName: string);
var
  FindRec: TFindRec;
  Entry: string;
begin
  if not FindFirst(Folder + '\*', FindRec) then
  begin
    Exit;
  end;

  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') and (CompareText(FindRec.Name, SkippedName) <> 0) and ((FindRec.Attributes and $400) = 0) then
      begin
        Entry := Folder + '\' + FindRec.Name;
        if not (RunIcacls('"' + Entry + '" /setowner *S-1-5-32-544 /L /Q') and RunIcacls('"' + Entry + '" /reset /L /Q')) then
        begin
          LogInstaller('WARNING: could not reset the permissions of ' + Entry);
        end;

        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          InheritPermissions(Entry, '');
        end;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

function RestrictFolder(const Folder, Grants, SkippedName: string): Boolean;
begin
  LogInstaller('Setting permissions of ' + Folder + ': ' + Grants);
  Result := RunIcacls('"' + Folder + '" /setowner *S-1-5-32-544 /Q') and
            RunIcacls('"' + Folder + '" /reset /Q') and
            RunIcacls('"' + Folder + '" /inheritance:r /grant:r ' + Grants + ' /Q');

  if Result then
  begin
    InheritPermissions(Folder, SkippedName);
    Exit;
  end;

  LogInstaller('ERROR: failed to set the permissions of ' + Folder);
  if not WizardSilent() then
  begin
    MsgBox('Setup could not limit access to ' + Folder + '. Other users of this computer may be able to change it.', mbError, MB_OK);
  end;
end;

function IsInFolder(const Path, Folder: string): Boolean;
begin
  Result := Pos(Lowercase(AddBackslash(Folder)), Lowercase(AddBackslash(Path))) = 1;
end;

// Program Files already limits changes to administrators, other locations may not
procedure RestrictAppFolder();
var
  App: string;
begin
  App := ExpandConstant('{app}');

  if not IsTaskSelected('installservice') or
     IsInFolder(App, ExpandConstant('{commonpf}')) or
     IsInFolder(App, ExpandConstant('{commonpf32}')) then
  begin
    Exit;
  end;

  ForceDirectories(App);
  RestrictFolder(App, '*S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F *S-1-5-32-545:(OI)(CI)RX', 'config');
end;

procedure RestrictConfigFolder();
var
  Config, Grants, AccountSid: string;
begin
  AccountSid := '';
  Config := ExpandConstant('{app}\config');
  Grants := '*S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F';

  if not IsTaskSelected('installservice') then
  begin
    AccountSid := ConfigUserSid;
  end
  else if ServiceExists('{#MyServiceName}') then
  begin
    AccountSid := GetServiceAccountSid();
    if AccountSid = '' then
    begin
      LogInstaller('WARNING: could not read the service account');
    end;
  end;

  // Setup already grants full access to the system and administrators
  if (AccountSid <> '') and (AccountSid <> 'S-1-5-18') and (AccountSid <> 'S-1-5-32-544') then
  begin
    Grants := Grants + ' *' + AccountSid + ':(OI)(CI)M';
  end;

  RestrictFolder(Config, Grants, '');
end;

procedure CreateOrUpdateService();
var
  ResultCode: Integer;
  Ok: Boolean;
begin
  if not IsTaskSelected('installservice') then
  begin
    if ServiceExists('{#MyServiceName}') then
    begin
      LogInstaller('Service task deselected on upgrade, removing existing service');
      StopAndDeleteService('{#MyServiceName}');
    end;
    Exit;
  end;

  if ServiceExists('{#MyServiceName}') then
  begin
    LogInstaller('Refreshing existing service definition');
    Ok := Exec(ExpandConstant('{sys}\sc.exe'), ExpandConstant('config "{#MyServiceName}" binPath= "\"{app}\{#MyAppExeName}\"" start= auto'), '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
  end
  else
  begin
    LogInstaller('Creating service');
    Ok := Exec(ExpandConstant('{sys}\sc.exe'), ExpandConstant('create "{#MyServiceName}" binPath= "\"{app}\{#MyAppExeName}\"" DisplayName= "{#MyAppName}" start= auto'), '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
  end;

  if not Ok then
  begin
    LogInstaller('ERROR: failed to create or configure the service, ResultCode=' + IntToStr(ResultCode));
    if not WizardSilent() then
      MsgBox('Failed to install the Cleanuparr service (error ' + IntToStr(ResultCode) + '). See ' + ExpandConstant('{app}\cleanuparr-installer.log') + ' for details.', mbError, MB_OK);
    Exit;
  end;

  Exec(ExpandConstant('{sys}\sc.exe'), 'description "{#MyServiceName}" "Cleanuparr download management service"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  LogInstaller('Starting service');
  if not (Exec(ExpandConstant('{sys}\sc.exe'), 'start "{#MyServiceName}"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and ((ResultCode = 0) or (ResultCode = 1056))) then
  begin
    LogInstaller('ERROR: failed to start the service, ResultCode=' + IntToStr(ResultCode));
    if not WizardSilent() then
      MsgBox('The Cleanuparr service was installed but failed to start (error ' + IntToStr(ResultCode) + '). See ' + ExpandConstant('{app}\cleanuparr-installer.log') + ' for details.', mbError, MB_OK);
  end;
end;

function InitializeSetup(): Boolean;
var
  ResultCode: Integer;
  StopConfirmed: Boolean;
begin
  Result := True;

  if ServiceExists('{#MyServiceName}') and IsServiceRunning('{#MyServiceName}') then
  begin
    // Nobody can answer a question in silent mode
    StopConfirmed := WizardSilent();
    if not StopConfirmed then
    begin
      StopConfirmed := MsgBox('Cleanuparr service is currently running and needs to be stopped for the installation. Continue?',
                              mbConfirmation, MB_YESNO) = IDYES;
    end;

    if StopConfirmed then
    begin
      LogInstaller('Stopping running service for update');
      ServiceStoppedForUpdate := True;
      Exec(ExpandConstant('{sys}\sc.exe'), 'stop "{#MyServiceName}"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

      if not WaitForServiceStop('{#MyServiceName}', 30) then
      begin
        LogInstaller('Service did not stop in time, force-killing the service process');
        Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /t /fi "SERVICES eq {#MyServiceName}"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      end;
    end
    else
    begin
      Result := False;
    end;
  end;
end;

// Returns an error message, or nothing when the user is known
function FindConfigUser(): string;
var
  Name: string;
begin
  Result := '';
  Name := Trim(ExpandConstant('{param:CONFIGUSER}'));

  if Name <> '' then
  begin
    ConfigUserSid := GetAccountSid(Name);
    if ConfigUserSid = '' then
    begin
      Result := 'Setup could not find the user ' + Name + ' given with /CONFIGUSER.';
    end;
    Exit;
  end;

  ConfigUserSid := GetDesktopUserSid();
  if ConfigUserSid = '' then
  begin
    ConfigUserSid := GetPreviousData('ConfigUserSid', '');
  end;

  if ConfigUserSid = '' then
  begin
    Result := 'Setup could not tell which user will run Cleanuparr. Run Setup again with /CONFIGUSER="COMPUTER\user", or install Cleanuparr as a Windows service.';
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): string;
var
  ResultCode: Integer;
begin
  Result := '';
  if IsTaskSelected('installservice') then
  begin
    Exit;
  end;

  Result := FindConfigUser();
  if Result = '' then
  begin
    Exit;
  end;

  Log(Result);
  LogInstaller('ERROR: ' + Result);
  EnableInstallerLog();
  if ServiceStoppedForUpdate then
  begin
    LogInstaller('Starting the service again');
    Exec(ExpandConstant('{sys}\sc.exe'), 'start "{#MyServiceName}"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  if ConfigUserSid <> '' then
  begin
    SetPreviousData(PreviousDataKey, 'ConfigUserSid', ConfigUserSid);
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  DeleteUserData := False;
  // {app} is known from the start of an uninstall
  EnableInstallerLog();

  if not UninstallSilent() then
  begin
    if MsgBox('Do you want to keep Cleanuparr''s configuration and logs?' + #13#10#13#10 +
              'Click Yes to keep them, or No to delete all data.',
              mbConfirmation, MB_YESNO) = IDNO then
    begin
      DeleteUserData := True;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  // {app} is resolved by ssInstall, so an upgrade gets its early lines on disk before file copy
  if CurStep = ssInstall then
  begin
    RestrictAppFolder();
    EnableInstallerLog();
  end
  else if CurStep = ssPostInstall then
  begin
    RestrictConfigFolder();
    CreateOrUpdateService();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    LogInstaller('=== Uninstall started ===');
    StopAndDeleteService('{#MyServiceName}');
    if RegDeleteKeyIncludingSubkeys(HKLM, 'SYSTEM\CurrentControlSet\Services\EventLog\Application\{#MyServiceName}') then
      LogInstaller('Removed EventLog source key')
    else
      LogInstaller('EventLog source key not present');
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    if DeleteUserData then
    begin
      LogInstaller('Deleting configuration and logs');
      DelTree(ExpandConstant('{app}\config'), True, True, True);
      DeleteFile(ExpandConstant('{app}\cleanuparr-installer.log'));
    end;
  end;
end;