; Set-up program for Dash Cam Video Player (Inno Setup 6).
; Installs for the current user only, so it never asks for administrator rights
; and the app can update itself later.
;
; Built by the pipeline with:
;   ISCC /DMyAppVersion=1.0.0 /DMyDisplayVersion=1.0.0-beta001 /DMyPackageName=DashCamVideoPlayer_1.0.0-beta001
;        /DSourceDir=<folder with DashCamVideoPlayer.exe> /DOutputDir=<folder> DashCamVideoPlayer.iss

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#ifndef MyDisplayVersion
  #define MyDisplayVersion MyAppVersion
#endif
#ifndef MyPackageName
  #define MyPackageName "DashCamVideoPlayer_" + MyDisplayVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\..\out\portable"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\out\installer"
#endif

[Setup]
AppId={{34BF2B5F-7FF2-4E0C-A0DF-1D2D87C01C74}
AppName=Dash Cam Video Player
AppVersion={#MyDisplayVersion}
AppVerName=Dash Cam Video Player {#MyDisplayVersion}
AppPublisher=Krishna Bhunia
AppPublisherURL=https://github.com/krishnabhunia/dash_cam_video_player
AppSupportURL=https://github.com/krishnabhunia/dash_cam_video_player/issues
AppUpdatesURL=https://github.com/krishnabhunia/dash_cam_video_player/releases
VersionInfoVersion={#MyAppVersion}
VersionInfoProductTextVersion={#MyDisplayVersion}
DefaultDirName={localappdata}\Programs\Dash Cam Video Player
DefaultGroupName=Dash Cam Video Player
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename={#MyPackageName}
SetupIconFile=..\..\common\src\DashCamVideoPlayer.App\Assets\app.ico
UninstallDisplayIcon={app}\DashCamVideoPlayer.exe
UninstallDisplayName=Dash Cam Video Player
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\DashCamVideoPlayer.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Dash Cam Video Player"; Filename: "{app}\DashCamVideoPlayer.exe"
Name: "{autodesktop}\Dash Cam Video Player"; Filename: "{app}\DashCamVideoPlayer.exe"; Tasks: desktopicon

[Run]
; After a normal install: the usual "start now" tick box.
Filename: "{app}\DashCamVideoPlayer.exe"; Description: "{cm:LaunchProgram,Dash Cam Video Player}"; Flags: nowait postinstall skipifsilent
; After an in-app update (silent, started with /relaunch=1): open the app again.
Filename: "{app}\DashCamVideoPlayer.exe"; Flags: nowait; Check: WantsRelaunch

[Code]
function WantsRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;
