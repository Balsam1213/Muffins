#ifndef AppVersion
  #error "Pass /DAppVersion=<version> to the compiler."
#endif
#ifndef SourceDir
  #error "Pass /DSourceDir=<self-contained publish directory> to the compiler."
#endif

[Setup]
AppId={{67D3C8D4-683D-4C77-9AD5-3F1AB34ED13C}
AppName=Muffins
AppVersion={#AppVersion}
AppPublisher=Muffins
AppPublisherURL=https://github.com/Balsam1213/Muffins
AppSupportURL=https://github.com/Balsam1213/Muffins/issues
VersionInfoVersion={#AppVersion}.0
DefaultDirName={localappdata}\Programs\Muffins
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\Muffins.exe
PrivilegesRequired=lowest
SetupArchitecture=x64
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.26100
SetupIconFile=..\assets\Muffins.ico
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimp"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Muffins"; Filename: "{app}\Muffins.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\Muffins.exe"; Description: "{cm:LaunchProgram,Muffins}"; Flags: nowait postinstall skipifsilent unchecked; Check: CanLaunchMuffins

[Code]
function CanLaunchMuffins: Boolean;
begin
  Result := not CheckForMutexes('Local\Muffins.Player');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand, InstalledExe: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;
  InstalledExe := ExpandConstant('{app}\Muffins.exe');
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run',
    'Muffins', StartupCommand) then
    if (CompareText(StartupCommand, InstalledExe) = 0) or
      (CompareText(StartupCommand, '"' + InstalledExe + '"') = 0) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Muffins');
end;
