#define RepoRoot AddBackslash(SourcePath) + "..\.."
#define PublishDir RepoRoot + "\artifacts\installer-publish"
#define UiProjectDir RepoRoot + "\src\HyperFetch.UI"

[Setup]
AppId={{A014F7F1-CF5D-4D0A-9EB5-118CD886419F}
AppName=X-Save
AppVersion=1.1.0
AppPublisher=Rin-svg
AppPublisherURL=https://github.com/Rin-svg/X-save
AppSupportURL=https://github.com/Rin-svg/X-save
AppUpdatesURL=https://github.com/Rin-svg/X-save
DefaultDirName={localappdata}\Programs\X-Save
DefaultGroupName=X-Save
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
SetupIconFile={#UiProjectDir}\Assets\X-Save.ico
LicenseFile={#SourcePath}\licence.txt
InfoBeforeFile={#SourcePath}\avant.txt
InfoAfterFile={#SourcePath}\apres.txt
OutputBaseFilename=X-Save-Setup-1.1.0
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
CloseApplicationsFilter=HyperFetch.UI.exe
RestartApplications=no
UninstallDisplayName=X-Save
UninstallDisplayIcon={app}\HyperFetch.UI.exe

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis supplémentaires :"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\X-Save"; Filename: "{app}\HyperFetch.UI.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\X-Save"; Filename: "{app}\HyperFetch.UI.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\HyperFetch.UI.exe"; Description: "Lancer X-Save"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent
