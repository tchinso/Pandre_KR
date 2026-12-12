; Pandre 설치 프로그램 (Inno Setup 6). 빌드 방법은 docs/packaging.md 참고.

#ifndef DistDir
  #error /DDistDir=<win-x64 게시 폴더>를 지정하세요.
#endif
#ifndef OutDir
  #error /DOutDir=<설치 파일 출력 폴더>를 지정하세요.
#endif
#ifndef AppVersion
  #error /DAppVersion=<프로젝트 버전>을 지정하세요.
#endif

#define AppName "Pandre"
#define AppPublisher "OMSociety"
#define AppUrl "https://github.com/tchinso/Pandre_KR"
#define AppExe "Pandre.Desktop.exe"

[Setup]
; Keep the AppId so upgrades use the existing installation.
AppId={{F65CEACF-37B0-4B3E-9AB6-6C84F3813756}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
DefaultDirName={localappdata}\Programs\Pandre
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutDir}
OutputBaseFilename=Pandre-{#AppVersion}-setup-win-x64
SetupIconFile=..\src\Pandre.Desktop\Assets\pandre.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕 화면 바로 가기 만들기"; Flags: unchecked

[Files]
Source: "{#DistDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{#AppName} 실행"; Flags: nowait postinstall skipifsilent
