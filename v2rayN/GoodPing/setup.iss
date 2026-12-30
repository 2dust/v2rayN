; Makes out\GoodPingVPN-setup-x64.exe from out\GoodPing VPN, with Inno Setup:
;   ISCC /DArch=x64 setup.iss      or x86, for a 32-bit Windows

#define Exe "..\..\out\GoodPing VPN\GoodPingVPN.exe"

[Setup]
AppId={{6B0E3B5E-0B57-4C0B-9E0B-7B8E6E0F6B1A}
AppName=GoodPing VPN
AppVersion={#GetStringFileInfo(Exe, "ProductVersion")}
AppPublisher=GoodPing
; In Program Files, where only an administrator can change what Tun mode runs as an administrator.
DefaultDirName={autopf}\GoodPing VPN
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
#else
; The 32-bit cores have no Tun mode on a 64-bit Windows, which has an app of its own.
ArchitecturesAllowed=x86os
#endif
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=Assets\app.ico
UninstallDisplayIcon={app}\GoodPingVPN.exe
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=force
OutputDir=..\..\out
OutputBaseFilename=GoodPingVPN-setup-{#Arch}

[InstallDelete]
Type: filesandordirs; Name: "{app}\bin"

[Files]
Source: "..\..\out\GoodPing VPN\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\GoodPing VPN"; Filename: "{app}\GoodPingVPN.exe"
Name: "{autodesktop}\GoodPing VPN"; Filename: "{app}\GoodPingVPN.exe"

[Run]
Filename: "{app}\GoodPingVPN.exe"; Description: "GoodPing VPN"; Flags: nowait postinstall skipifsilent runasoriginaluser
; The app updates itself with /SILENT /update=1, see Update.cs.
Filename: "{app}\GoodPingVPN.exe"; Flags: nowait runasoriginaluser; Check: IsUpdate

[Code]
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\GoodPing VPN"
