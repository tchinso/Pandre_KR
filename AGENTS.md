# Pandre 저장소 작업 규칙

하위 디렉터리에 별도 `AGENTS.md`가 있으면 해당 디렉터리의 규칙을 우선합니다.

## 프로젝트

Pandre는 바이두 넷디스크용 Windows 데스크톱 클라이언트입니다. C#으로 바이두의 Cookie 기반 HTTP 인터페이스에 연결합니다. 브라우저 엔진, 별도 백엔드, 원격 측정 SDK를 추가하지 않습니다. 소스는 GPL-3.0으로 제공됩니다.

- .NET 10, Avalonia 12.2.1과 Fluent 테마, CommunityToolkit.Mvvm 8.4.2, ProtectedData 11.0.1. 배포 패키지는 aria2 1.37.0을 독립 자식 프로세스로 실행합니다.
- 바이두 프로토콜에 손대기 전에 [개발 문서](docs/开发文档.md) §3, §4b, §4c를, UI에 손대기 전에 §6을 읽습니다. 패키징은 [배포 문서](docs/packaging.md)를 따릅니다.

## 빌드와 검증

저장소 안에서만 `dotnet`을 실행합니다. `global.json`은 SDK 10.0.405를 기준으로 .NET 10의 최신 기능 밴드까지 허용합니다.

```powershell
dotnet restore Pandre.slnx
dotnet build src/Pandre.Desktop/Pandre.Desktop.csproj -c Release --no-incremental
dotnet run --project src/Pandre.Desktop/Pandre.Desktop.csproj -c Release
```

- Release 전체 빌드에서 오류와 경고가 0이어야 합니다. XAML 컴파일 캐시 때문에 필요하면 프로젝트의 기존 `bin`, `obj`를 정리한 뒤 재빌드합니다.
- 앱을 실제 실행하고 영향받는 로그인, 목록, 검색, 파일 관리, 공유, 다운로드 또는 업로드 흐름을 확인합니다. 시작이나 다운로드를 변경했다면 실제 작업을 큐에 넣어 확인합니다. 폴더 다운로드는 중첩, 빈 폴더, 같은 파일명과 실패 처리를 점검합니다.
- UI는 밝은 테마와 어두운 테마에서 화면을 캡처해 확인합니다. `PANDRE_AUTOCHECK` 값은 `0` 바이두, `2` 다운로드, `3` 설정입니다. `PANDRE_LOGINPANEL=1`은 QR 창을 표시합니다.
- 실계정 QR 인증, 바이두 작업과 같은 수동 검증은 사용자 협조가 필요합니다. 인증 없이 진행한 실행이나 로컬 테스트와 구분해 보고합니다.
- 정상 종료하면 aria2 자식 프로세스도 정리됩니다. 앱을 강제 종료했다면 그 앱이 시작한 aria2만 정리합니다.

## 모듈별 계약

- `Pandre.Core`는 프로토콜, 모델, 바이두 로그인과 자격 증명을 담당합니다. UI 라이브러리를 참조하지 않습니다. 서버 엔드포인트와 매개변수는 문서의 관측값을 따릅니다. 검증된 근거로 바꾸고 해당 문서에 반영합니다.
- `Pandre.Download`는 aria2 프로세스와 큐를 담당합니다. `IPanClient`와 Core 모델을 사용합니다. 여기서는 `await`에 `ConfigureAwait(false)`를 붙이고, 작업별 aria2 연결 옵션은 엔진의 `_connections`와 같은 값을 사용합니다.
- `Pandre.Desktop`은 Core와 Download에 의존합니다. 앱 시작 시 `MainViewModel.InitAsync`가 `AppServices.StartDownloads`와 로그인 초기화를 연결합니다. 파일 작업 팝업은 `MainWindow.axaml`의 창 수준 오버레이에 배치합니다.
- 모든 넷디스크 HTTP 요청은 `PanHttp.CreateClient`를 거칩니다. 여기서 바이두 응답의 `charset=utf8`을 정규화합니다. `IPanClient`에 선택 기능을 추가할 때는 기본 구현에서 `NotSupportedException`을 던집니다.
- Windows 바이두 자격 증명은 `%APPDATA%\Pandre\credentials\`에서 현재 사용자 범위 DPAPI로 처리합니다. Cookie, 토큰과 비밀이 소스, 로그, 오류 메시지 또는 일반 JSON에 들어가지 않게 합니다.
- 기존 설정 키와 바이두 자격 증명 파일의 호환성을 유지합니다. 설정은 `%APPDATA%\Pandre\settings.json`에 저장합니다.

## UI와 배포

- 테마 색상과 전역 스타일은 `App.axaml`의 `ThemeDictionaries`와 스타일에 둡니다. View에서는 `DynamicResource`로 참조합니다. 투명 자리 표시자는 `Transparent`를 사용할 수 있습니다.
- `AccentColor`, `AccentBrush`, `NavSelectedBrush`, `OnAccentBrush`는 밝은 테마와 어두운 테마 사전에 각각 둡니다. `AccentService`가 런타임에 덮어쓰며, 강조색 바탕 위의 전경은 `OnAccentBrush`를 사용합니다. Avalonia를 올릴 때 ComboBox, Button, Card의 Fluent 리소스 키를 확인합니다.
- Avalonia 애니메이션의 대상은 Visual이어야 합니다. Transform 전환은 `MainWindow.axaml.cs`의 `UpdateNavIndicator`처럼 Border에 붙입니다. 창은 `WindowDecorations="BorderOnly"`와 자체 제목 표시줄을 사용합니다. `Border.row-card`의 호버는 배경색만 바꿉니다.
- UI 스레드에서 `.Result` 또는 `.GetAwaiter().GetResult()`로 비동기 호출을 기다리지 않습니다. 백그라운드에서 시작한 작업의 예외는 처리합니다.
- 아이콘을 바꾸면 `assets/icons/`의 원본과 채움 전개 SVG, `Icons.Brand.cs`, 7프레임 `Assets/pandre.ico`를 함께 갱신합니다. 16/24/32 픽셀은 작은 아이콘 원본, 나머지는 일반 아이콘 원본에서 렌더링합니다. 프로젝트의 `ApplicationIcon`과 MainWindow의 `Icon`을 모두 설정합니다.
- 앱에서 레지스트리 쓰기, 탐색기 통합, 자동 시작 기능을 추가하지 않습니다. aria2 실행 파일과 라이선스는 게시 EXE 옆의 `assets/windows/`에 둡니다.
- OpenList와 AList의 AGPL 코드를 가져오지 않습니다. README의 감사의 말과 라이선스 항목을 유지합니다.
- 커밋은 한 가지 주제와 중국어 한 줄 요약을 사용합니다. 줄바꿈은 `.gitattributes`에 따릅니다.
