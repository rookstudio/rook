; Per-user Rook installer. The package is assembled by scripts/package-windows.ps1:
;   rook-launcher.exe, bin\{rl, rl-complete, rookd}.exe, bin\modules\, app\ (Flutter shell).
;
; Build:
;   ISCC.exe /DAppVersion=0.1.0-pre /DStageDir=..\artifacts\rook-win-x64 installer\rook.iss
;
; The installer is deliberately per-user (PrivilegesRequired=lowest): the launcher, daemon and
; game state all live under the signed-in user's profile, so installation and updates need no UAC.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef StageDir
  #error StageDir must be defined by the package script
#endif

[Setup]
AppId={{7F1F3E2A-5B4C-4D8E-9A1F-2C3D4E5F6071}
AppName=Rook
AppVerName=Rook {#AppVersion}
AppVersion={#AppVersion}
AppPublisher=Rook Studio
AppPublisherURL=https://github.com/rookstudio/rook
AppSupportURL=https://github.com/rookstudio/rook/issues
DefaultDirName={localappdata}\Programs\Rook
DefaultGroupName=Rook
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=Rook-Setup-{#AppVersion}
SetupIconFile=..\src\Re.Cli.App\Brand\rl.ico
UninstallDisplayIcon={app}\app\rook_desktop.exe
UninstallDisplayName=Rook
SetupMutex=RookSetupMutex
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesEnvironment=yes
UsePreviousAppDir=yes
LicenseFile=..\LICENSE
SetupLogging=yes

[Tasks]
Name: "startup"; Description: "Start Rook in the background when I sign in"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Rook"; Filename: "{app}\rook-launcher.exe"; WorkingDir: "{app}"; Comment: "Rook launcher"
Name: "{userstartup}\Rook"; Filename: "{app}\rook-launcher.exe"; Parameters: "--background"; Tasks: startup; Comment: "Rook background launcher"

[Run]
Filename: "{app}\rook-launcher.exe"; Description: "Launch Rook"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\rook-launcher.exe"; Parameters: "--stop"; RunOnceId: "StopRook"; Flags: runhidden waituntilterminated

[Code]
const
  EnvironmentKey = 'Environment';

function CommandLineHas(const Value: string): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), Value) = 0 then
      Result := True;
  end;
end;

procedure AddToPath(const Directory: string);
var
  Existing: string;
  Updated: string;
begin
  if not RegQueryStringValue(HKCU, EnvironmentKey, 'Path', Existing) then
    Existing := '';

  if Pos(Lowercase(Directory) + ';', Lowercase(Existing) + ';') = 0 then
  begin
    if (Existing <> '') and (Existing[Length(Existing)] <> ';') then
      Existing := Existing + ';';
    Updated := Existing + Directory;
    RegWriteExpandStringValue(HKCU, EnvironmentKey, 'Path', Updated);
  end;
end;

procedure RemoveFromPath(const Directory: string);
var
  Existing: string;
  Lower: string;
  Needle: string;
  Position: Integer;
  Removed: Boolean;
begin
  if not RegQueryStringValue(HKCU, EnvironmentKey, 'Path', Existing) then
    Exit;

  if CompareText(Existing, Directory) = 0 then
  begin
    RegWriteExpandStringValue(HKCU, EnvironmentKey, 'Path', '');
    Exit;
  end;

  Removed := False;
  Needle := Lowercase(Directory);
  Lower := Lowercase(Existing);

  // Remove a leading "Directory;" without touching any other separator or empty entry.
  if Pos(Needle + ';', Lower) = 1 then
  begin
    Existing := Copy(Existing, Length(Directory) + 2, Length(Existing));
    Removed := True;
    Lower := Lowercase(Existing);
  end;

  // Remove a trailing ";Directory".
  if (Length(Lower) >= Length(Needle) + 1) and
     (Copy(Lower, Length(Lower) - Length(Needle), Length(Needle) + 1) = ';' + Needle) then
  begin
    Existing := Copy(Existing, 1, Length(Existing) - Length(Needle) - 1);
    Removed := True;
    Lower := Lowercase(Existing);
  end;

  // Remove every remaining ";Directory;" occurrence. Replacing the entry plus one separator
  // keeps the other separators, including empty PATH entries, byte-for-byte intact.
  Position := Pos(';' + Needle + ';', Lower);
  while Position > 0 do
  begin
    Existing := Copy(Existing, 1, Position) +
      Copy(Existing, Position + Length(Needle) + 2, Length(Existing));
    Removed := True;
    Lower := Lowercase(Existing);
    Position := Pos(';' + Needle + ';', Lower);
  end;

  if Removed then
    RegWriteExpandStringValue(HKCU, EnvironmentKey, 'Path', Existing);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not CommandLineHas('/NOPATH')) then
    AddToPath(ExpandConstant('{app}\bin'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RemoveFromPath(ExpandConstant('{app}\bin'));
end;

const
  SynchronizeAccess = $00100000;
  WaitObject0 = 0;

function OpenProcess(Access: LongWord; Inherit: Boolean; Pid: LongWord): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Timeout: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

// The in-app updater launches this installer with /WAITPID=<launcher pid> and /RELAUNCH.
// The launcher stays alive until the desktop exits, so this wait covers both processes.
function WaitForUpdatingLauncher(): Boolean;
var
  Pid: LongWord;
  Process: THandle;
begin
  Pid := StrToIntDef(ExpandConstant('{param:WAITPID|0}'), 0);
  if Pid = 0 then
    Result := True
  else
  begin
    Process := OpenProcess(SynchronizeAccess, False, Pid);
    if Process = 0 then
      Result := True
    else
    begin
      Result := WaitForSingleObject(Process, 30000) = WaitObject0;
      CloseHandle(Process);
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  Launcher: String;
begin
  Result := '';
  if not WaitForUpdatingLauncher() then
    Result := 'Rook did not close in time. Close it and run the installer again.'
  else
  begin
    Launcher := ExpandConstant('{app}\rook-launcher.exe');
    if FileExists(Launcher) then
      Exec(Launcher, '--stop', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

function RelaunchRequested(): Boolean;
var
  Index: Integer;
begin
  Result := False;
  if WizardSilent then
  begin
    for Index := 1 to ParamCount do
    begin
      if CompareText(ParamStr(Index), '/RELAUNCH') = 0 then
        Result := True;
    end;
  end;
end;

procedure DeinitializeSetup();
var
  ResultCode: Integer;
  Launcher: String;
begin
  if RelaunchRequested() then
  begin
    Launcher := ExpandConstant('{app}\rook-launcher.exe');
    if FileExists(Launcher) then
    begin
      Log('Relaunching ' + Launcher);
      // Start in this process first: ExecAsOriginalUser can defer the child until after setup
      // exits on a hardened runner, which leaves the update looking like it never relaunched.
      // The per-user installer normally runs unelevated; fall back to the original-user context
      // when a direct start is refused.
      if not Exec(Launcher, '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode) then
        ExecAsOriginalUser(Launcher, '', ExpandConstant('{app}'), SW_SHOWNORMAL,
          ewNoWait, ResultCode);
    end;
  end;
end;
