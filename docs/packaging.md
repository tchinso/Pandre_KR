# Windows 빌드 및 패키징

저장소 루트에서 실행합니다. `global.json`에 지정된 .NET 10 SDK가 필요합니다. 설치 프로그램은 공식 한국어 번역이 포함된 Inno Setup 6.5 이상으로 컴파일합니다. [Inno Setup 언어 목록](https://jrsoftware.org/inno-setup/translations)

## 휴대용 EXE

```powershell
dotnet publish src/Pandre.Desktop/Pandre.Desktop.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o dist
if ($LASTEXITCODE) { throw 'Pandre 게시에 실패했습니다.' }
Get-ChildItem -LiteralPath dist -Filter *.pdb -Recurse -File | Remove-Item
Copy-Item -LiteralPath LICENSE -Destination dist
```

`dist/Pandre.Desktop.exe`를 실행합니다. `dist/assets/windows/`에는 `aria2c.exe`, `aria2-COPYING.txt`, `aria2-SOURCE.txt`가 있어야 합니다. 휴대용으로 배포할 때는 EXE, `assets/`, `LICENSE`를 같은 폴더에 넣습니다.

## 한국어 설치 프로그램

`winget install --id JRSoftware.InnoSetup -e`로 컴파일러를 설치할 수 있습니다. 아래는 사용자 범위 설치 예시입니다. 순수 게시 결과를 임시 폴더에 만든 뒤 설치 프로그램을 `dist`에 출력합니다.

```powershell
$stage = Join-Path ([IO.Path]::GetTempPath()) ("pandre-setup-" + [guid]::NewGuid())
$output = (New-Item -ItemType Directory -Path dist -Force).FullName
$version = (Select-Xml -Path src/Pandre.Desktop/Pandre.Desktop.csproj -XPath '//Version').Node.InnerText

dotnet publish src/Pandre.Desktop/Pandre.Desktop.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
  -o $stage
if ($LASTEXITCODE) { throw 'Pandre 게시에 실패했습니다.' }
Get-ChildItem -LiteralPath $stage -Filter *.pdb -Recurse -File | Remove-Item
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" "/DDistDir=$stage" "/DOutDir=$output" "/DAppVersion=$version" build/pandre.iss
if ($LASTEXITCODE) { throw '설치 프로그램 컴파일에 실패했습니다.' }
```

`dist/Pandre-<버전>-setup-win-x64.exe`는 기본적으로 `%LOCALAPPDATA%\Programs\Pandre`에 관리자 권한 요청 없이 설치합니다. 패키징 후 실행 파일과 aria2 포함 여부, 한국어 설치 화면, 실행과 종료를 확인합니다.
