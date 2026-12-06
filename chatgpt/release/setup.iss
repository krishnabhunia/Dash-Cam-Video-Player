[Setup]
AppId=QuboPlayerD-r1
AppName=Qubo Player
AppVersion={#PackageVersion}
DefaultDirName={localappdata}\Programs\QuboPlayer
DefaultGroupName=Qubo Player
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
OutputBaseFilename=Qubo_Player_{#PackageVersion}
Compression=lzma2
CloseApplications=yes
UninstallDisplayIcon={app}\Qubo.exe
Uninstallable=not PackageSmoke
CreateUninstallRegKey=not PackageSmoke

[Files]
#include "payload.iss"

[INI]
Filename: "{app}\installed.flag"; Section: "Qubo"; Key: "Version"; String: "{#PackageVersion}"

[UninstallDelete]
Type: files; Name: "{app}\installed.flag"

[Icons]
Name: "{group}\Qubo Player"; Filename: "{app}\Qubo.exe"; Check: not PackageSmoke

[Run]
Filename: "{app}\tools\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Preparing Microsoft WebView2…"; Check: NeedsWebView
Filename: "{app}\Qubo.exe"; Description: "Open Qubo Player"; Flags: postinstall nowait skipifsilent
Filename: "{app}\Qubo.exe"; Flags: nowait skipifnotsilent; Check: RestartAfterUpdate

[Code]
function PackageSmoke: Boolean;
begin
  Result := ExpandConstant('{param:QuboPackageSmoke|0}') = '1';
end;

function NeedsWebView: Boolean;
var
  V: String;
  RegKey: String;
begin
  RegKey := 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  Result := not PackageSmoke;
  if RegQueryStringValue(HKLM32, RegKey, 'pv', V) and (V <> '') and (V <> '0.0.0.0') then Result := False;
  if RegQueryStringValue(HKCU, RegKey, 'pv', V) and (V <> '') and (V <> '0.0.0.0') then Result := False;
end;

function RestartAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:QuboRestart|0}') = '1';
end;
