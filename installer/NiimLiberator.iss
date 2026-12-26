; Built by tools/build-release.fsx, which passes AppVersion and Staging.
;
; Everything is installed for the current user without administrator rights. Only the Windows printer
; needs them: the program asks when it adds or removes it.

#define AppName "NiimLiberator"
#define Program "{app}\NiimLiberator.Tray.exe"

[Setup]
AppId={{0C1B9F0E-6C1B-4F0A-9C39-5E0B21A78531}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=TDesu
DefaultDirName={localappdata}\Programs\{#AppName}
PrivilegesRequired=lowest
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputBaseFilename={#AppName}-Setup-{#AppVersion}
SetupIconFile=..\src\NiimLiberator.Tray\Assets\niimliberator.ico
UninstallDisplayIcon={#Program}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; StopProgram below ends it without a question.
CloseApplications=no

[Tasks]
Name: autostart; Description: "Start when I sign in to Windows"
Name: printer; Description: "Add the printer to Windows (asks for administrator rights)"

[InstallDelete]
; An update must not leave libraries of the previous version behind.
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#Staging}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{#Program}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{#Program}"" --background"; Tasks: autostart
; The setting can also be switched on later in the application.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: uninsdeletevalue

[Run]
Filename: "{#Program}"; Parameters: "--add-printer"; StatusMsg: "Adding the printer to Windows..."; Tasks: printer
Filename: "{#Program}"; Flags: nowait skipifsilent
; An update passes /RUN=--updated, so that the window comes back.
Filename: "{#Program}"; Parameters: "{param:run|--background}"; Flags: nowait skipifnotsilent

[UninstallRun]
Filename: "{#Program}"; Parameters: "--remove-printer"; RunOnceId: "RemovePrinter"

[Code]
procedure StopProgram;
var
  ExitCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM NiimLiberator.Tray.exe', '',
    SW_HIDE, ewWaitUntilTerminated, ExitCode);
  // Windows lets go of the files a moment after the process is gone.
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopProgram;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    StopProgram;
end;
