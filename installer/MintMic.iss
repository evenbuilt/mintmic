; MintMic's installer. Built by ..\build-installer.ps1, which passes:
;   AppVersion, AppDir (where MintMic.exe is), Work (where terms.rtf, privacy.rtf and the studio engine are), Out
;   WithVbCable   VB-CABLE goes along. Only with VB-Audio's agreement, see README.md in this folder.
;   Sign          signs setup and uninstaller with the sign tool called "mintmic"
;   Test          a separate copy for trying the installer: other name, no admin, never in the way of the real one

#ifndef CableDir
  #define CableDir "vb-cable\package"
#endif

#ifdef Test
  #define Name "MintMic Test"
  #define Id "{{5B0E7C1B-3C0B-4E49-9B1E-7C1D1F2A9E01}"
  #define Instance "Local\MintMic-dev-3f6d2a71"
  #define Ext ".mintmictest"
  #define ProgId "MintMicTest.Profile"
#else
  #define Name "MintMic"
  #define Id "{{8E5B7F0A-52C4-4B7B-A6C8-0D2D3B6E4F17}"
  #define Instance "Local\MintMic-3f6d2a71"
  #define Ext ".mintmic"
  #define ProgId "MintMic.Profile"
#endif

[Setup]
AppId={#Id}
AppName={#Name}
AppVersion={#AppVersion}
AppVerName={#Name} {#AppVersion}
AppPublisher=MintMic
AppPublisherURL=https://www.mintmic.com
AppSupportURL=https://www.mintmic.com/help
AppUpdatesURL=https://www.mintmic.com/download
AppContact=support@mintmic.com
AppCopyright=MintMic, www.mintmic.com
; The same for every file, so it says nothing about the PC it was built on.
TouchDate=2026-01-01
TouchTime=12:00
TimeStampsInUTC=yes
VersionInfoVersion={#AppVersion}
VersionInfoProductName=MintMic
DefaultDirName={autopf}\{#Name}
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
; Options is the last page before installing, so its button says Install.
DisableReadyPage=yes
LicenseFile={#Work}\terms.rtf
InfoBeforeFile={#Work}\privacy.rtf
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
ChangesAssociations=yes
; MintMic closes itself when asked, see QuitMintMic. Nothing else is ever closed.
CloseApplications=no
RestartIfNeededByRun=no
UninstallDisplayIcon={app}\MintMic.exe
UninstallDisplayName={#Name}
OutputDir={#Out}
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=..\src\MintMic\Assets\MintMic.ico
; The app's dark theme (Theme\Colors.xaml), with a solid mint panel on the first and last page.
WizardStyle=modern dark windows11 hidebevels
WizardBackColor=#0B0C0E
WizardImageBackColor=#46E0B9
WizardSmallImageBackColor=#0B0C0E
WizardImageFile=art\side-*.png
WizardSmallImageFile=art\small-*.png
#ifdef Test
PrivilegesRequired=lowest
OutputBaseFilename=MintMicSetup-test
#else
PrivilegesRequired=admin
OutputBaseFilename=MintMicSetup
#endif
#ifdef Sign
SignTool=mintmic
SignedUninstaller=yes
#endif

[Messages]
SetupAppTitle=MintMic Setup
SetupWindowTitle=MintMic Setup
WelcomeLabel1=Make your mic sound better in one click
#ifdef WithVbCable
WelcomeLabel2=This installs MintMic {#AppVersion} and the virtual mic your apps will listen to.%n%nWindows asks for permission because adding a mic to Windows takes a driver.
#else
WelcomeLabel2=This installs MintMic {#AppVersion}.%n%nWindows asks for permission because MintMic is installed for everyone who uses this PC.
#endif
WizardLicense=Terms of use
LicenseLabel=MintMic is free. These are the terms.
LicenseLabel3=You can go on when you accept them.
LicenseAccepted=I &accept the terms
LicenseNotAccepted=I &don't accept them
WizardInfoBefore=Privacy
InfoBeforeLabel=Your voice never leaves your PC.
InfoBeforeClickLabel=Here is what MintMic keeps and what it doesn't.
WizardSelectDir=Where to install
SelectDirDesc=The suggested folder is fine for almost everyone.
SelectDirLabel3=MintMic goes into this folder.
SelectDirBrowseLabel=To pick another one, click Browse.
WizardSelectComponents=What would you like first?
SelectComponentsDesc=You can switch everything on and off later.
SelectComponentsLabel2=The core already has Auto-Tune, noise removal and the studio finish. The rest is up to you. In Gaming, MintMic always runs the light version.
WizardSelectTasks=Options
SelectTasksDesc=You can change these later.
SelectTasksLabel2=What would you like?
WizardInstalling=Installing
InstallingLabel=This takes a moment.
FinishedHeadingLabel=MintMic is ready
FinishedLabel=Next, MintMic listens to your mic for a few seconds and tunes it for you.
FinishedLabelNoIcons=Next, MintMic listens to your mic for a few seconds and tunes it for you.
ClickFinish=
FinishedRestartLabel=One restart, and your virtual mic is ready. MintMic opens by itself afterwards.
YesRadio=&Restart now
NoRadio=I'll restart &later
ConfirmUninstall=Remove %1 from this PC?
UninstalledAll=%1 is gone from this PC.
UninstalledAndNeedsRestart=%1 is gone. Restart your PC to finish removing the virtual mic. Restart now?

[Types]
Name: "full"; Description: "Full suite: every mode and effect"
Name: "core"; Description: "Optimized: just the core, as light as it gets"
Name: "custom"; Description: "Let me pick"; Flags: iscustom

; The app knows these as "extras", see Core\SetupTasks.cs.
[Components]
Name: "main"; Description: "MintMic: Auto-Tune, noise removal, studio finish, four modes"; Types: full core custom; Flags: fixed
Name: "coach"; Description: "Mic coach: tells you when to move closer or when your room echoes"; Types: full core
Name: "echo"; Description: "Echo reduction: takes out some of the room"; Types: full
Name: "studio"; Description: "Studio noise removal: gets more out, uses more of your processor"; Types: full
Name: "artist"; Description: "Singing and Rap modes, with reverb, delay and doubling"; Types: full

[Tasks]
#ifdef WithVbCable
Name: "cable"; Description: "Virtual mic (needed): VB-CABLE by VB-Audio, www.vb-cable.com. It's donationware."; Check: CableMissing
#endif
Name: "startup"; Description: "Start MintMic with Windows, so your sound is always on"
Name: "desktop"; Description: "Shortcut on the desktop"
Name: "startmenu"; Description: "Shortcut in the Start menu"

[Files]
; With the few Windows parts of .NET next to it. Inside the exe they would be unpacked to a folder anyone's program
; can write to, and the uninstaller runs MintMic with admin rights.
Source: "{#AppDir}\*"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Work}\mintmic-engine-studio.exe"; DestDir: "{app}"; Flags: ignoreversion; Components: studio
Source: "..\TERMS.md"; DestDir: "{app}"; DestName: "Terms.txt"; Flags: ignoreversion
Source: "..\OPEN-SOURCE.md"; DestDir: "{app}"; DestName: "Open source.txt"; Flags: ignoreversion
Source: "..\LICENSES.txt"; DestDir: "{app}"; DestName: "Licenses.txt"; Flags: ignoreversion
Source: "{#Work}\open-source.rtf"; Flags: dontcopy
#ifdef WithVbCable
; Exactly as VB-Audio ships it.
Source: "{#CableDir}\*"; DestDir: "{app}\VB-CABLE"; Flags: ignoreversion; Tasks: cable
#endif
; The last file. What has to run comes right after it: Inno decides about a restart as soon as the files are in place.
Source: "..\PRIVACY.md"; DestDir: "{app}"; DestName: "Privacy.txt"; Flags: ignoreversion; AfterInstall: AfterFiles

[InstallDelete]
; Not ticked any more.
Type: files; Name: "{app}\mintmic-engine-studio.exe"; Components: not studio

[Icons]
Name: "{autodesktop}\{#Name}"; Filename: "{app}\MintMic.exe"; Tasks: desktop
Name: "{autoprograms}\{#Name}"; Filename: "{app}\MintMic.exe"; Tasks: startmenu

[Registry]
; Double-clicking a profile file shows it in MintMic.
Root: HKA; Subkey: "Software\Classes\{#Ext}"; ValueType: string; ValueData: "{#ProgId}"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueData: "MintMic profile"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueData: "{app}\MintMic.exe,0"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueData: """{app}\MintMic.exe"" ""%1"""

[Run]
; MintMic started its own update, so it comes back by itself.
#ifdef Test
Filename: "{app}\MintMic.exe"; Parameters: "--offscreen"; Flags: nowait runasoriginaluser; Check: IsSelfUpdate
#else
Filename: "{app}\MintMic.exe"; Flags: nowait runasoriginaluser; Check: IsSelfUpdate
#endif
Filename: "{app}\MintMic.exe"; Description: "Launch MintMic"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunOnceKey = 'Software\Microsoft\Windows\CurrentVersion\RunOnce';
  CableKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:VBCABLE {87459874-1236-4469}';

var
  HadStartup, IsUpgrade, OptionsShown, CableRemoved, KeepProfiles: Boolean;
  HadExtras: String;

function OpenEvent(Access: DWORD; Inherit: BOOL; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

{ Asks a running MintMic to close, wherever it was started from. Copies from before the installer can't be asked. }
function QuitMintMic: Boolean;
var
  Quit: THandle;
  I: Integer;
begin
  Result := not CheckForMutexes('{#Instance}');
  while not Result do begin
    Quit := OpenEvent(2, False, '{#Instance}-quit');
    if Quit <> 0 then begin
      SetEvent(Quit);
      CloseHandle(Quit);
      for I := 1 to 50 do
        if CheckForMutexes('{#Instance}') then Sleep(200);
    end;
    Result := not CheckForMutexes('{#Instance}');
    if Result then
      Sleep(700) { its file is free a moment after it lets go of the name }
    else if SuppressibleMsgBox('MintMic is still running. Right-click its icon near the clock, choose Quit, then click Retry.', mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
      exit;
  end;
end;

{ MintMic runs its installer with /UPDATE when someone clicks Update in it. Everything stays the way they have it. }
function IsSelfUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/UPDATE') = 0 then Result := True;
end;

function CableMissing: Boolean;
begin
#ifdef Test
  Result := not RegKeyExists(HKCU, 'Software\MintMicTestCable');
#else
  Result := not RegKeyExists(HKLM64, CableKey) and not RegKeyExists(HKLM32, CableKey);
#endif
end;

function InitializeSetup: Boolean;
var
  Value: String;
begin
  Result := True;
  HadStartup := RegQueryStringValue(HKCU, RunKey, 'MintMic', Value);
end;

procedure InitializeWizard;
var
  Text: AnsiString;
begin
  { After Terms and Privacy: what is open, and whose work is inside. }
  ExtractTemporaryFile('open-source.rtf');
  LoadStringFromFile(ExpandConstant('{tmp}\open-source.rtf'), Text);
  CreateOutputMsgMemoPage(wpInfoBefore, 'Open source', 'What is open in MintMic, and whose work is inside.', 'Every license is installed as Licenses.txt.', Text);
  IsUpgrade := WizardForm.PrevAppDir <> '';
  { What was ticked last time. Copies from before there was anything to tick had the core, and an update keeps it at that. }
  if IsUpgrade and not RegQueryStringValue(HKA, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#emit SetupSetting("AppId")}') + '_is1', 'Inno Setup: Selected Components', HadExtras) then begin
    WizardForm.TypesCombo.ItemIndex := 1;
    WizardForm.TypesCombo.OnChange(WizardForm.TypesCombo);
  end;
#ifdef Test
  WizardForm.Position := poDesigned;
  WizardForm.Left := -20000;
#endif
end;

procedure CurPageChanged(Page: Integer);
#ifndef WithVbCable
var
  Note: TNewStaticText;
#endif
begin
  if Page <> wpSelectTasks then exit;
  WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  if OptionsShown then exit;
  OptionsShown := True;
  { It may have been switched in MintMic since the last install. }
  if IsUpgrade then
    if HadStartup then WizardSelectTasks('startup') else WizardSelectTasks('!startup');
#ifdef WithVbCable
  if CableMissing then begin
    WizardSelectTasks('cable');
    WizardForm.TasksList.ItemEnabled[0] := False;
  end;
#else
  if CableMissing then begin
    WizardForm.TasksList.Height := ScaleY(110);
    Note := TNewStaticText.Create(WizardForm);
    Note.Parent := WizardForm.SelectTasksPage;
    Note.AutoSize := False;
    Note.WordWrap := True;
    Note.SetBounds(0, WizardForm.TasksList.Top + ScaleY(122), WizardForm.SelectTasksPage.Width, ScaleY(40));
    Note.Caption := 'Your apps will listen to a virtual mic. When MintMic starts, it shows you how to add one.';
  end;
#endif
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not QuitMintMic then Result := 'MintMic is still running. Quit it from its icon near the clock, then try again.';
end;

function Extras: String;
begin
  { Unchanged since the last time, so whatever was switched in MintMic since then counts. }
  if IsUpgrade and (IsSelfUpdate or (WizardSelectedComponents(False) = HadExtras)) then begin
    Result := 'keep';
    exit;
  end;
  Result := '';
  if WizardIsComponentSelected('coach') then Result := Result + ',coach';
  if WizardIsComponentSelected('echo') then Result := Result + ',echo';
  if WizardIsComponentSelected('studio') then Result := Result + ',studio';
  if WizardIsComponentSelected('artist') then Result := Result + ',artist';
  if Result = '' then Result := 'none' else Delete(Result, 1, 1);
end;

procedure AfterFiles;
var
  Code: Integer;
  Startup: String;
begin
  if IsUpgrade and (IsSelfUpdate or (WizardIsTaskSelected('startup') = HadStartup)) then Startup := 'keep'
  else if WizardIsTaskSelected('startup') then Startup := 'on'
  else Startup := 'off';
  { Before the driver: MintMic takes down which mic and headphones Windows uses now, to put them back later. }
  ExecAsOriginalUser(ExpandConstant('{app}\MintMic.exe'), '--installed startup=' + Startup + ' extras=' + Extras, '', SW_HIDE, ewWaitUntilTerminated, Code);
#ifdef WithVbCable
  if not WizardIsTaskSelected('cable') then exit;
  WizardForm.StatusLabel.Caption := 'Adding the virtual mic...';
  WizardForm.FilenameLabel.Caption := '';
  Exec(ExpandConstant('{app}\VB-CABLE\VBCABLE_Setup_x64.exe'), '-i -h', ExpandConstant('{app}\VB-CABLE'), SW_SHOW, ewWaitUntilTerminated, Code);
#endif
end;

#ifdef WithVbCable
procedure CurStepChanged(Step: TSetupStep);
begin
  if (Step <> ssPostInstall) or not WizardIsTaskSelected('cable') then exit;
  if not CableMissing then begin
    { So the uninstaller only ever removes a driver that came with MintMic. }
    RegWriteStringValue(HKA, 'Software\{#Name}', 'AddedVbCable', '1');
    RegWriteStringValue(HKCU, RunOnceKey, '{#Name}', '"' + ExpandConstant('{app}\MintMic.exe') + '"');
  end else
    SuppressibleMsgBox('Windows didn''t add the virtual mic. MintMic shows you how to add it when it starts.', mbInformation, MB_OK, IDOK);
end;

{ Only a new driver needs one: VB-Audio asks for it. }
function NeedRestart: Boolean;
begin
  Result := WizardIsTaskSelected('cable') and not CableMissing;
  if Result then Log('A restart is needed for the virtual mic.');
#ifdef Test
  Result := False; { a test never restarts the PC }
#endif
end;
#endif

{ ---------------------------------------------------------------- uninstall }

function InitializeUninstall: Boolean;
begin
  Result := QuitMintMic;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Code: Integer;
  Added, Profiles: String;
begin
  if Step <> usUninstall then exit;
  { /PROFILES=keep or /PROFILES=remove answers it beforehand. }
  Profiles := Lowercase(ExpandConstant('{param:PROFILES|ask}'));
  if (Profiles = 'keep') or (Profiles = 'remove') then KeepProfiles := Profiles = 'keep'
  else KeepProfiles := SuppressibleMsgBox('Keep your profiles and tunings? They''ll be there if you install MintMic again.', mbConfirmation, MB_YESNO, IDYES) = IDYES;
  if KeepProfiles then Profiles := 'keep' else Profiles := 'remove';
  Exec(ExpandConstant('{app}\MintMic.exe'), '--uninstalling profiles=' + Profiles, '', SW_HIDE, ewWaitUntilTerminated, Code);
  if RegQueryStringValue(HKA, 'Software\{#Name}', 'AddedVbCable', Added) and not CableMissing then
    if SuppressibleMsgBox('Remove the virtual mic (VB-CABLE) too? Keep it if another app uses it.', mbConfirmation, MB_YESNO, IDYES) = IDYES then begin
      Exec(ExpandConstant('{app}\VB-CABLE\VBCABLE_Setup_x64.exe'), '-u -h', ExpandConstant('{app}\VB-CABLE'), SW_SHOW, ewWaitUntilTerminated, Code);
      CableRemoved := CableMissing;
    end;
  RegDeleteKeyIncludingSubkeys(HKA, 'Software\{#Name}');
  RegDeleteValue(HKCU, RunOnceKey, '{#Name}');
end;

function UninstallNeedRestart: Boolean;
begin
  Result := CableRemoved;
  if Result then Log('A restart is needed to finish removing the virtual mic.');
#ifdef Test
  Result := False;
#endif
end;
