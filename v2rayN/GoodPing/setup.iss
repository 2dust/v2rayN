; Makes out\GoodPingVPN-setup.exe from out\GoodPing VPN, with Inno Setup.

[Setup]
AppId={{6B0E3B5E-0B57-4C0B-9E0B-7B8E6E0F6B1A}
AppName=GoodPing VPN
AppVersion=1.0.0
AppPublisher=GoodPing
; In Program Files, where only an administrator can change what Tun mode runs as an administrator.
DefaultDirName={autopf}\GoodPing VPN
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=Assets\app.ico
UninstallDisplayIcon={app}\GoodPingVPN.exe
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=force
OutputDir=..\..\out
OutputBaseFilename=GoodPingVPN-setup

[InstallDelete]
Type: filesandordirs; Name: "{app}\bin"

[Files]
Source: "..\..\out\GoodPing VPN\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\GoodPing VPN"; Filename: "{app}\GoodPingVPN.exe"
Name: "{autodesktop}\GoodPing VPN"; Filename: "{app}\GoodPingVPN.exe"

[Run]
Filename: "{app}\GoodPingVPN.exe"; Description: "GoodPing VPN"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\GoodPing VPN"
