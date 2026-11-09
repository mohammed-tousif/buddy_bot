; Inno Setup 6 script for a per-user installer (no admin). Build after scripts\publish.ps1:
;   iscc scripts\installer.iss      -> dist\BuddyBot-Setup-<version>.exe
; Inno Setup is not bundled with this repository; install it from https://jrsoftware.org/isinfo.php.
#define AppVersion "0.2.0"

[Setup]
AppId={{6B3E1F2A-6A6E-4C1F-9E3E-2B6A0D5B7C11}
AppName=Buddy
AppVersion={#AppVersion}
AppPublisher=Buddy Bot (personal build)
DefaultDirName={localappdata}\Programs\BuddyBot
DefaultGroupName=Buddy
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=BuddyBot-Setup-{#AppVersion}
SetupIconFile=..\src\Buddy.App\Assets\buddy.ico
UninstallDisplayIcon={app}\buddy.ico
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes

[Files]
Source: "..\publish\Buddy\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion; Excludes: "install.ps1,uninstall.ps1"

[Icons]
Name: "{userprograms}\Buddy"; Filename: "{app}\Buddy.exe"; IconFilename: "{app}\buddy.ico"

[Run]
Filename: "{app}\Buddy.exe"; Description: "Start Buddy now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{cmd}"; Parameters: "/c taskkill /im Buddy.exe /f"; Flags: runhidden; RunOnceId: "StopBuddy"

[Registry]
; Remove the optional launch-at-sign-in entry on uninstall (Buddy creates it only if the user enables it).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "BuddyBot"; Flags: uninsdeletevalue dontcreatekey
