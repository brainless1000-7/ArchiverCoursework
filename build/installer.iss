; Скрипт інсталятора Inno Setup (https://jrsoftware.org/isinfo.php).
; Спершу виконайте build\publish.ps1, потім скомпілюйте цей файл в Inno Setup.
; Результат: build\Output\ArchiverSetup.exe — його й отримує користувач.

#define AppName "Архіватор"
#define AppVersion "1.0.0"
#define AppExe "ArchiverApp.exe"

[Setup]
AppId={{6C1E6F0B-5B7B-4F7E-9C55-0F4C2A1D9E31}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\Archiver
DefaultGroupName={#AppName}
OutputBaseFilename=ArchiverSetup
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x86compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern

[Languages]
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[Tasks]
Name: "desktopicon"; Description: "Створити ярлик на робочому столі"; Flags: unchecked
Name: "assoc"; Description: "Відкривати файли .zip, .tar.gz, .rar, .ace у «Архіваторі»"; Flags: unchecked

[Files]
; 64-розрядна збірка для x64, 32-розрядна — для 32-розрядної Windows 10.
Source: "..\publish\win-x64\*"; Excludes: "appsettings.json"; DestDir: "{app}"; Check: Is64BitInstallMode; Flags: recursesubdirs ignoreversion
Source: "..\publish\win-x86\*"; Excludes: "appsettings.json"; DestDir: "{app}"; Check: not Is64BitInstallMode; Flags: recursesubdirs ignoreversion
; Налаштування копіюються лише при першому встановленні й не перезаписуються при оновленні.
Source: "..\publish\win-x64\appsettings.json"; DestDir: "{app}"; Flags: onlyifdoesntexist

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\Archiver.Archive"; ValueType: string; ValueData: "Архів"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Archiver.Archive\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.zip\OpenWithProgids"; ValueType: string; ValueName: "Archiver.Archive"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.rar\OpenWithProgids"; ValueType: string; ValueName: "Archiver.Archive"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.ace\OpenWithProgids"; ValueType: string; ValueName: "Archiver.Archive"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.gz\OpenWithProgids"; ValueType: string; ValueName: "Archiver.Archive"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc

[Run]
Filename: "{app}\{#AppExe}"; Description: "Запустити «{#AppName}»"; Flags: nowait postinstall skipifsilent
