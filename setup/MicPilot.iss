; MicPilot-Setup.exe: the program, its microphone (driver) and, if wanted, camera and AI models. Built by build.sh.
#define Version "0.9.5"
#define Runtime "windowsdesktop-runtime-10.0.16-win-x64.exe"
#define Driver "USBip-0.9.8.1-x64.exe"

[Setup]
AppId={{6F0E3C52-2E3B-4D0A-9C55-7B1D9E9A41C7}
AppName=MicPilot
AppVersion={#Version}
AppPublisher=MicPilot
AppPublisherURL=https://github.com/harshmahilang7/MicPilot
DefaultDirName={autopf}\MicPilot
DisableProgramGroupPage=yes
DisableDirPage=auto
LicenseFile=..\LICENSE
SetupIconFile=..\assets\micpilot.ico
UninstallDisplayIcon={app}\MultiMic.exe
UninstallDisplayName=MicPilot
OutputBaseFilename=MicPilot-Setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic
CloseApplications=no
#ifdef Try
PrivilegesRequired=lowest
Uninstallable=no
#else
PrivilegesRequired=admin
#endif

[Types]
Name: "custom"; Description: "Choose"; Flags: iscustom

[Components]
Name: "main"; Description: "MicPilot: best microphone, noise cancellation, only my voice"; Types: custom; Flags: fixed
Name: "camera"; Description: "MicPilot Camera: turn the camera off and on in any meeting"; Types: custom
Name: "ai"; Description: "AI: meeting notes and daily notes (5.8 GB)"; Flags: checkablealone
Name: "ai\english"; Description: "AI: speak Hindi, be heard in English in your own voice (3 GB more)"; Flags: dontinheritcheck
Name: "ai\hindi"; Description: "AI: fluent Hindi in your own voice (1.6 GB more, NVIDIA graphics card only)"; Flags: dontinheritcheck

[Tasks]
Name: "autostart"; Description: "Start MicPilot with Windows"

[Files]
Source: "{#Stage}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.lib,*.exp,\runtimes\linux-*,\runtimes\win-x86"; Components: main; Flags: ignoreversion recursesubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Components: main; Flags: ignoreversion
Source: "..\THIRD-PARTY.md"; DestDir: "{app}"; Components: main; Flags: ignoreversion
Source: "devices.ps1"; DestDir: "{app}"; Components: main; Flags: ignoreversion
Source: "licences\*"; DestDir: "{app}\licences"; Components: main; Flags: ignoreversion
#ifndef Try
Source: "{#Parts}\{#Runtime}"; DestDir: "{tmp}"; Flags: deleteafterinstall nocompression; Check: NeedsRuntime
Source: "{#Parts}\{#Driver}"; DestDir: "{tmp}"; Flags: deleteafterinstall nocompression; Check: NeedsDriver
#endif

#ifndef Try
[Icons]
Name: "{autoprograms}\MicPilot"; Filename: "{app}\MultiMic.exe"; Parameters: "--open-settings"

[Registry]
; Says that the driver came with MicPilot, so that only then it goes with MicPilot.
Root: HKLM; Subkey: "Software\MicPilot"; ValueType: dword; ValueName: "Driver"; ValueData: 1; Check: NeedsDriver; Flags: uninsdeletekey

[Run]
Filename: "{tmp}\{#Runtime}"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installing .NET (Microsoft)..."; Check: NeedsRuntime
Filename: "{tmp}\{#Driver}"; Parameters: "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"; StatusMsg: "Installing the driver of the MicPilot microphone..."; Check: NeedsDriver
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\devices.ps1"""; StatusMsg: "Clearing old microphone entries..."; Flags: runhidden
Filename: "{app}\MultiMic.Camera.exe"; Parameters: "--install"; StatusMsg: "Adding MicPilot Camera..."; Components: camera; Flags: runhidden
Filename: "{sys}\reg.exe"; Parameters: "add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v MultiMic /d ""\""{app}\MultiMic.exe\"""" /f"; Tasks: autostart; Flags: runhidden runasoriginaluser
Filename: "{sys}\reg.exe"; Parameters: "delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v MultiMic /f"; Tasks: not autostart; Flags: runhidden runasoriginaluser
; What is ticked is downloaded by MicPilot itself, in the background, while it can be used already.
Filename: "{app}\MultiMic.exe"; Parameters: "--open-settings --get {code:Wanted}"; Components: ai; Flags: nowait runasoriginaluser
Filename: "{app}\MultiMic.exe"; Parameters: "--open-settings"; Description: "Start MicPilot"; Components: not ai; Flags: nowait postinstall runasoriginaluser

[UninstallRun]
Filename: "{app}\MultiMic.exe"; Parameters: "--quit"; RunOnceId: "Quit"; Flags: runhidden
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\devices.ps1"" -All"; RunOnceId: "Devices"; Flags: runhidden
Filename: "{app}\MultiMic.Camera.exe"; Parameters: "--uninstall"; RunOnceId: "Camera"; Flags: runhidden
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /tn ""\MultiMic\Camera off"" /f"; RunOnceId: "TaskOff"; Flags: runhidden
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /tn ""\MultiMic\Camera on"" /f"; RunOnceId: "TaskOn"; Flags: runhidden
Filename: "{sys}\reg.exe"; Parameters: "delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v MultiMic /f"; RunOnceId: "Autostart"; Flags: runhidden

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\MultiMic"
Type: files; Name: "{commonpf64}\MultiMic\MultiMic.Camera.exe"
Type: dirifempty; Name: "{commonpf64}\MultiMic"
#endif

[Code]
function Wanted(Param: String): String;
begin
  Result := 'notes';
  if WizardIsComponentSelected('ai\english') then Result := Result + ',english';
  if WizardIsComponentSelected('ai\hindi') then Result := Result + ',hindi';
end;

#ifndef Try
var DriverMissing, DriverKnown: Boolean;

function NeedsRuntime: Boolean;
var Found: TFindRec;
begin
  Result := not FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), Found);
  if not Result then FindClose(Found);
end;

{ Asked once, before anything is installed: afterwards the driver is there. }
function NeedsDriver: Boolean;
begin
  if not DriverKnown then DriverMissing := not FileExists(ExpandConstant('{commonpf64}\USBip\usbip.exe'));
  DriverKnown := True;
  Result := DriverMissing;
end;

procedure Quit(Folder: String);
var Code: Integer;
begin
  if FileExists(Folder + '\MultiMic.exe') then Exec(Folder + '\MultiMic.exe', '--quit --keep-mic', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  NeedsDriver;
  Quit(ExpandConstant('{app}'));
  Result := '';
end;

{ A copy started from another folder. }
procedure CurStepChanged(Step: TSetupStep);
begin
  if (Step = ssPostInstall) and not NeedsRuntime then Quit(ExpandConstant('{app}'));
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var Code: Integer; Driver: Cardinal;
begin
  if Step = usUninstall then begin
    if RegQueryDWordValue(HKLM, 'Software\MicPilot', 'Driver', Driver) and FileExists(ExpandConstant('{commonpf64}\USBip\unins000.exe')) then
      if MsgBox('Remove the driver of the MicPilot microphone (USBip) as well?' + #13#10#13#10 + 'Say no if another program uses it.', mbConfirmation, MB_YESNO) = IDYES then
        Exec(ExpandConstant('{commonpf64}\USBip\unins000.exe'), '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
  if (Step = usPostUninstall) and DirExists(ExpandConstant('{userappdata}\MultiMic')) then
    if MsgBox('Delete your settings, your registered voice and what MicPilot learned as well?' + #13#10#13#10 + 'Your notes stay in any case.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{userappdata}\MultiMic'), True, True, True);
end;
#endif
