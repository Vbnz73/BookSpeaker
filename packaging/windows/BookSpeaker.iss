#ifndef AppVersion
  #define AppVersion "2.1.0"
#endif
#ifndef StageDir
  #define StageDir "..\..\build\stage"
#endif

#define AppName "BookSpeaker"
#define AppId "{{B2F2E9C1-6C47-4D0A-AF9C-8A4F5B91A27E}}"

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=BookSpeaker
SetupIconFile=..\..\src\BookSpeaker.App\Assets\BookSpeaker.ico
DefaultDirName={localappdata}\Programs\BookSpeaker
DefaultGroupName=BookSpeaker
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
DisableProgramGroupPage=yes
OutputDir=..\..\build\dist
OutputBaseFilename=BookSpeaker-Setup-{#AppVersion}
SetupLogging=yes
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
UninstallDisplayName=BookSpeaker
UninstallDisplayIcon={app}\BookSpeaker.exe
CloseApplications=yes
RestartApplications=no
ChangesAssociations=no
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=BookSpeaker
VersionInfoDescription=BookSpeaker - электронная читалка с озвучиванием

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"; Flags: unchecked

[Dirs]
Name: "{localappdata}\BookSpeaker\piper-dictionaries"

[Files]
Source: "{#StageDir}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageDir}\piper-runtime\*"; DestDir: "{localappdata}\BookSpeaker\piper-runtime"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageDir}\piper-voices\*"; DestDir: "{localappdata}\BookSpeaker\piper-voices"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageDir}\piper-dictionaries\user.txt"; DestDir: "{localappdata}\BookSpeaker\piper-dictionaries"; DestName: "user.txt"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#StageDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\BookSpeaker"; Filename: "{app}\BookSpeaker.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\BookSpeaker"; Filename: "{app}\BookSpeaker.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\BookSpeaker.exe"; Description: "Запустить BookSpeaker"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
function InitializeSetup(): Boolean;
var
  DataDir: String;
  RuntimeExe: String;
begin
  DataDir := ExpandConstant('{localappdata}\BookSpeaker');
  RuntimeExe := AddBackslash(DataDir) + 'piper-runtime\python.exe';

  if DirExists(DataDir) and not FileExists(RuntimeExe) then
  begin
    MsgBox(
      'Обнаружена старая папка данных BookSpeaker:' + #13#10 + DataDir + #13#10#13#10 +
      'Чтобы не смешивать старые настройки с новой версией, закройте старый BookSpeaker ' +
      'и вручную переименуйте эту папку в BookSpeaker.old. Установщик ничего не удаляет ' +
      'и не переименовывает самостоятельно.' + #13#10#13#10 +
      'После переименования запустите установщик ещё раз.',
      mbError, MB_OK);
    Result := False;
    Exit;
  end;

  Result := True;
end;
