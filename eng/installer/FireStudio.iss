; Inno Setup script for the FireStudio installer. Do not run it by hand: eng\package-installer.ps1 builds
; the app, stages the files and passes the /D defines below.
;
;   AppVersion   product version, e.g. 0.9.0-beta (read from FireStudio.App.csproj)
;   NumericVersion  the same without the suffix, as four numbers: 0.9.0.0
;   StageDir     the staged app files (build output, minus debug files, plus the Visual C++ runtime)
;   PrereqDir    holds the .NET Desktop Runtime installer that is run when the runtime is missing
;   OutputDir    where the setup .exe goes
;   RepoDir      the repository root
;   DotNetMajor  major version of the .NET Desktop Runtime the app targets, e.g. 10

#ifndef AppVersion
  #error Pass /DAppVersion=... (use eng\package-installer.ps1)
#endif
#ifndef NumericVersion
  #error Pass /DNumericVersion=... (use eng\package-installer.ps1)
#endif

#define AppName "FireStudio"
#define AppExe "FireStudio.exe"
#define RuntimeInstaller "windowsdesktop-runtime-win-x64.exe"

[Setup]
; The AppId identifies FireStudio to Windows across versions: never change it, or upgrades install side by side.
AppId={{6D0F3B7E-2C41-4B8A-9E55-7A1F0C3D8E92}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=FireStudio
VersionInfoVersion={#NumericVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile={#RepoDir}\src\FireStudio.App\Assets\FireStudio.ico
OutputDir={#OutputDir}
OutputBaseFilename=FireStudio-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; Program Files needs administrator rights. /CURRENTUSER on the command line installs for one user without them.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
; An upgrade closes a running FireStudio first and starts it again.
CloseApplications=yes
RestartApplications=yes
; File associations below tell Explorer to refresh its icons and Open with lists.
ChangesAssociations=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
; Firebird database files are FireStudio's own business; .sql is shared with other editors, so it is opt-in.
Name: "assocfdb"; Description: "Open Firebird database files (.fdb) with {#AppName}"; GroupDescription: "File associations:"
Name: "assocsql"; Description: "Open SQL script files (.sql) with {#AppName}"; GroupDescription: "File associations:"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Extracted only when the runtime is missing, and deleted after the install.
Source: "{#PrereqDir}\{#RuntimeInstaller}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsDotNetRuntime

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The app opens a path given on its command line (a .fdb as a local database, a .sql in a new SQL tab) and hands it
; to a running instance. HKA is HKLM for an all-users install and HKCU for /CURRENTUSER. Uninstall removes only what is added here.
Root: HKA; Subkey: "Software\Classes\FireStudio.Database"; ValueType: string; ValueData: "Firebird database"; Flags: uninsdeletekey; Tasks: assocfdb
Root: HKA; Subkey: "Software\Classes\FireStudio.Database\DefaultIcon"; ValueType: string; ValueData: "{app}\{#AppExe},0"; Tasks: assocfdb
Root: HKA; Subkey: "Software\Classes\FireStudio.Database\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assocfdb
Root: HKA; Subkey: "Software\Classes\.fdb"; ValueType: string; ValueData: "FireStudio.Database"; Flags: uninsdeletevalue; Tasks: assocfdb
Root: HKA; Subkey: "Software\Classes\.fdb\OpenWithProgids"; ValueType: string; ValueName: "FireStudio.Database"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assocfdb
Root: HKA; Subkey: "Software\Classes\FireStudio.SqlScript"; ValueType: string; ValueData: "SQL script"; Flags: uninsdeletekey; Tasks: assocsql
Root: HKA; Subkey: "Software\Classes\FireStudio.SqlScript\DefaultIcon"; ValueType: string; ValueData: "{app}\{#AppExe},0"; Tasks: assocsql
Root: HKA; Subkey: "Software\Classes\FireStudio.SqlScript\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assocsql
Root: HKA; Subkey: "Software\Classes\.sql"; ValueType: string; ValueData: "FireStudio.SqlScript"; Flags: uninsdeletevalue; Tasks: assocsql
Root: HKA; Subkey: "Software\Classes\.sql\OpenWithProgids"; ValueType: string; ValueName: "FireStudio.SqlScript"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assocsql

[Run]
; The runtime installer asks for administrator rights itself, hence shellexec.
Filename: "{tmp}\{#RuntimeInstaller}"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installing the .NET {#DotNetMajor} Desktop Runtime..."; Flags: shellexec waituntilterminated; Check: NeedsDotNetRuntime
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; The app's own update runs this installer silently with /RELAUNCH=1 and wants FireStudio back afterwards,
; as the signed-in user (not as the administrator the installer runs as).
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

; Saved connections, settings and logs live in the user's AppData (Roaming and Local\FireStudio), not here,
; so an upgrade or uninstall leaves them alone.

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

// True when no .NET Desktop Runtime of the major version the app targets is installed.
function NeedsDotNetRuntime: Boolean;
var
  Versions: TArrayOfString;
  I: Integer;
begin
  Result := True;
  if RegGetValueNames(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Versions) then
    for I := 0 to GetArrayLength(Versions) - 1 do
      if Pos('{#DotNetMajor}.', Versions[I]) = 1 then
      begin
        Result := False;
        Exit;
      end;
end;
