#ifndef Arch
  #define Arch "x64"
#endif

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#define AppName "ControlYourDrivers"
#define AppExeName "ControlYourDrivers.App.exe"
#define SourceDir "..\artifacts\win-" + Arch

[Setup]
AppId={{9C2E7B10-4D3A-4E8B-B112-8A0F5C9E3D01}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=DiploTech | jesuscastilla
AppPublisherURL=https://www.diplotech.es
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=ControlYourDrivers-Setup-{#Arch}-v{#AppVersion}
SetupIconFile=..\src\ControlYourDrivers.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.17763

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent shellexec
