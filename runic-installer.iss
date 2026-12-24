; Runic Windows 11 Installer (Inno Setup 6)
; Produces: installer\Runic-Installer-x64.exe
; Default install is per-user ({userappdata}\Runic) with zero admin prompt,
; and users can override to Program Files ({commonpf64}\Runic) via the directory wizard.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#ifndef SourceDir
  #define SourceDir "publish"
#endif

#define AppName "Runic"
#define AppPublisher "Runic"
#define AppExeName "Runic.App.exe"
#define AppMutexName "Local\Runic.SingleInstance.Mutex"
#define StartupValueName "Runic"

[Setup]
AppId={{8E74F9C2-5B31-4D8E-9A14-3C7F20A1B901}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppComments=Zero-idle SkiaSharp top-edge bar, HUD, and productivity shell for Windows 11.
DefaultDirName={userappdata}\{#AppName}
DefaultGroupName={#AppName}
AllowNoIcons=yes
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=installer
OutputBaseFilename=Runic-Installer-x64
SetupIconFile=Runic\Runic.App\runic.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Launch Runic automatically at Windows startup"; GroupDescription: "Startup:"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startmenu"; Description: "Create Start Menu shortcut"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "Runic\Runic.Platform.Win32\NativeMethods.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "Runic\Runic.App\runic.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "Runic\Runic.App\Assets\runic-mono.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion
; Optional default config template: only copied if present and never overwrites user config
Source: "{#SourceDir}\config.json"; DestDir: "{userappdata}\{#AppName}"; Flags: onlyifdoesntexist skipifsourcedoesntexist uninsneveruninstall

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\runic.ico"; Tasks: startmenu
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"; Tasks: startmenu
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\runic.ico"; Tasks: desktopicon

[Registry]
; Per-user startup entry (cleaned automatically on uninstall because uninsdeletevalue is set)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#StartupValueName}"; ValueData: """{app}\{#AppExeName}"""; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Clean transient runtime state left by previous AppBar registrations; preserve user config/notes unless manually deleted
Type: files; Name: "{userappdata}\{#AppName}\appbar.state"

[Code]
procedure CloseRunningRunic();
var
  ResultCode: Integer;
begin
  // Graceful close first so AppBarController runs SHAppBarMessage(ABM_REMOVE) cleanly
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if ResultCode = 0 then
  begin
    Sleep(650);
    // Fallback force close only if the running process still lingers after WM_CLOSE
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExeName} /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningRunic();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningRunic();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Ensure any stale startup key (including from prior installs) is removed cleanly
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#StartupValueName}');
  end;
end;
