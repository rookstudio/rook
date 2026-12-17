; Per-user Rook CLI installer. The package is assembled by scripts/package-windows.ps1:
;   bin\{rl, rl-complete}.exe, bin\modules\, VERSION, LICENSE, LICENSES\
;
; Build:
;   ISCC.exe /DAppVersion=0.1.0-pre /DStageDir=..\artifacts\rook-win-x64 installer\rook.iss
;
; The installer is deliberately per-user (PrivilegesRequired=lowest): the launcher and game state
; all live under the signed-in user's profile, so installation needs no UAC.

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
UninstallDisplayIcon={app}\bin\rl.exe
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

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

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
