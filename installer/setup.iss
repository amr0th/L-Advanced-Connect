; Built by installer\build.ps1
#define AppVersion GetVersionNumbersString("..\publish\L-Advanced-Connect.exe")
[Setup]
AppId={{6C0E3B0B-7F0D-4B0E-9C0E-3A5C7C0F2A41}
AppName=L-Advanced-Connect
AppVersion={#AppVersion}
AppVerName=L-Advanced-Connect
AppPublisher=Ricardo Henriques
DefaultDirName={autopf}\L-Advanced-Connect
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
SetupIconFile=..\src\LAdvancedConnect\app.ico
UninstallDisplayIcon={app}\L-Advanced-Connect.exe
OutputDir=output
OutputBaseFilename=L-Advanced-Connect-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"

[InstallDelete]
; The name until version 0.7.2. An update stays in the folder that is already in use.
Type: files; Name: "{autoprograms}\L-Connect Advanced.lnk"
Type: files; Name: "{autodesktop}\L-Connect Advanced.lnk"
; The program file until version 0.8.0
Type: files; Name: "{app}\LConnectClone.exe"
Type: files; Name: "{app}\LConnectClone.dll"
Type: files; Name: "{app}\LConnectClone.deps.json"
Type: files; Name: "{app}\LConnectClone.runtimeconfig.json"
Type: filesandordirs; Name: "{app}\OpenRGB"

[UninstallDelete]
; Downloaded by the program. An update keeps it.
Type: filesandordirs; Name: "{app}\ffmpeg"
Type: filesandordirs; Name: "{localappdata}\L-Advanced-Connect\ffmpeg"
Type: filesandordirs; Name: "{localappdata}\LConnectClone\ffmpeg"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs
Source: "..\THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
; Optional folder next to the installer. Files the user already has are kept, also when the program is removed.
Source: "{src}\components\themes\*"; DestDir: "{localappdata}\L-Advanced-Connect\l-connect"; Flags: external skipifsourcedoesntexist recursesubdirs createallsubdirs onlyifdoesntexist uninsneveruninstall
Source: "{src}\components\fonts\*"; DestDir: "{localappdata}\L-Advanced-Connect\fonts"; Flags: external skipifsourcedoesntexist onlyifdoesntexist uninsneveruninstall

[Icons]
Name: "{autoprograms}\L-Advanced-Connect"; Filename: "{app}\L-Advanced-Connect.exe"
Name: "{autodesktop}\L-Advanced-Connect"; Filename: "{app}\L-Advanced-Connect.exe"; Tasks: desktopicon

[Run]
Filename: "{src}\components\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "Installing the PawnIO driver..."; Check: InstallsPawnIO
Filename: "{app}\L-Advanced-Connect.exe"; Parameters: "--repair-logon"; Flags: runhidden
Filename: "{app}\L-Advanced-Connect.exe"; Description: "Open L-Advanced-Connect"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""L-Advanced-Connect"""; Flags: runhidden; RunOnceId: "LogonTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""L-Connect Advanced"""; Flags: runhidden; RunOnceId: "OldLogonTask"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "L-Advanced-Connect"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "LConnectClone"; Flags: uninsdeletevalue dontcreatekey

[Code]
// The program can be hidden in the tray, and its files cannot be deleted while it runs.
function InitializeUninstall: Boolean;
begin
  Result := True;
  while Result and CheckForMutexes('Local\LConnectClone.Running') do
    Result := not UninstallSilent and (MsgBox('L-Advanced-Connect is running. Right-click its icon next to the clock and choose "Close completely", then try again.', mbError, MB_RETRYCANCEL) = IDRETRY);
end;

function MissesPawnIO: Boolean;
begin
  Result := not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO');
end;

function InstallsPawnIO: Boolean;
begin
  Result := IsAdminInstallMode and MissesPawnIO and FileExists(ExpandConstant('{src}\components\PawnIO_setup.exe'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and not WizardSilent and MissesPawnIO and not InstallsPawnIO then
    MsgBox('The PawnIO driver is not installed. Without it, the processor sensors and the memory lights are not available.' + #13#10#13#10 + 'You can get it at https://pawnio.eu', mbInformation, MB_OK);
end;
