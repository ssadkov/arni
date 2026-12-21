; Per-user Setup for the net48 Arni build.
; Keep AppVersion in step with the numeric part of the application version.

#ifndef AppVersion
#define AppVersion "0.1.12"
#endif
#ifndef AppNumericVersion
#define AppNumericVersion "0.1.12"
#endif
#ifndef Arch
#define Arch "x64"
#endif
#if Arch == "x86"
#ifndef BuildDir
#define BuildDir "..\dist\publish\x86"
#endif
#define SetupSuffix "-x86"
#else
#ifndef BuildDir
#define BuildDir "..\dist\publish\x64"
#endif
#define SetupSuffix "-x64"
#endif

[Setup]
AppId={{9A38DA0B-ECAE-473E-A798-85B32D3D0F0B}
AppName=Arni
AppVersion={#AppVersion}
AppVerName=Arni {#AppVersion}
AppPublisher=Arnion
AppPublisherURL=https://github.com/ssadkov/arni-lite
AppSupportURL=https://github.com/ssadkov/arni-lite/issues
AppUpdatesURL=https://github.com/ssadkov/arni-lite/releases
VersionInfoVersion={#AppNumericVersion}.0
VersionInfoCompany=Arnion
VersionInfoDescription=Arni Setup
VersionInfoProductName=Arni
DefaultDirName={localappdata}\Programs\Arni
DefaultGroupName=Arni
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=ArniSetup-{#AppVersion}{#SetupSuffix}
SetupIconFile=..\src\ArniLite.App\ArniLite.ico
UninstallDisplayIcon={app}\ArniLite.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
#if Arch == "x86"
ArchitecturesAllowed=x86compatible
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=6.1sp1
AppMutex=Local\ArniLite.SingleInstance
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.Launch=Запустить Arni
english.Launch=Launch Arni
russian.NeedNet48=Для Arni нужен .NET Framework 4.8 или новее. Установите его с сайта Microsoft и запустите Setup ещё раз.%n%nhttps://dotnet.microsoft.com/download/dotnet-framework/net48
english.NeedNet48=Arni needs .NET Framework 4.8 or newer. Install it from Microsoft, then run Setup again.%n%nhttps://dotnet.microsoft.com/download/dotnet-framework/net48

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#BuildDir}\*.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\*.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\en\*.resources.dll"; DestDir: "{app}\en"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#BuildDir}\kk\*.resources.dll"; DestDir: "{app}\kk"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\Arni"; Filename: "{app}\ArniLite.exe"
Name: "{autodesktop}\Arni"; Filename: "{app}\ArniLite.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ArniLite.exe"; Description: "{cm:Launch}"; Flags: nowait postinstall skipifsilent; Check: not IsAppUpdate
Filename: "{app}\ArniLite.exe"; Flags: nowait; Check: IsAppUpdate

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  LegacyLinkPath, AppPath, LegacyTarget: String;
  Shell, LegacyLink: Variant;
begin
  if CurStep <> ssPostInstall then Exit;

  LegacyLinkPath := ExpandConstant('{autoprograms}\Arni Lite.lnk');
  if not FileExists(LegacyLinkPath) then Exit;
  if not FileExists(ExpandConstant('{autoprograms}\Arni.lnk')) then Exit;

  { Previous installers left a duplicate Start Menu entry on upgrades. }
  try
    AppPath := ExpandConstant('{app}\ArniLite.exe');
    Shell := CreateOleObject('WScript.Shell');
    LegacyLink := Shell.CreateShortcut(LegacyLinkPath);
    LegacyTarget := LegacyLink.TargetPath;
    if CompareText(LegacyTarget, AppPath) = 0 then
      if not DeleteFile(LegacyLinkPath) then
        Log('Could not remove the legacy Arni Lite Start Menu shortcut.');
  except
    Log('Could not inspect the legacy Arni Lite Start Menu shortcut.');
  end;
end;

function IsAppUpdate: Boolean;
begin
  Result := ExpandConstant('{param:ARNIUPDATE|0}') = '1';
end;

function InitializeSetup: Boolean;
var
  Release: Cardinal;
  WaitCount: Integer;
begin
  Result := False;
  if IsAppUpdate then
  begin
    { The application saves its draft, starts Setup and exits normally. Never kill an agent turn. }
    WaitCount := 0;
    while CheckForMutexes('Local\ArniLite.SingleInstance') and (WaitCount < 300) do
    begin
      Sleep(200);
      WaitCount := WaitCount + 1;
    end;
    if CheckForMutexes('Local\ArniLite.SingleInstance') then Exit;
  end;
  Release := 0;
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040) then
  begin
    Result := True;
  end
  else
  begin
    MsgBox(ExpandConstant('{cm:NeedNet48}'), mbCriticalError, MB_OK);
    Result := False;
  end;
end;
