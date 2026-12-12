# Pandre

바이두 넷디스크용 한국어 Windows 데스크톱 클라이언트입니다. 바이두 모바일 앱으로 QR 로그인한 뒤 파일을 관리하고 다운로드할 수 있습니다.

## 실행

Windows 10 이상 x64에서 `dist/Pandre.Desktop.exe`를 실행하세요. 휴대용 배포본을 옮길 때는 같은 위치에 `assets/windows/` 폴더도 함께 옮기세요. 설치 프로그램은 한국어로 제공되며, 휴대용과 설치형 모두 .NET 런타임을 포함합니다. [빌드 및 배포 방법](docs/packaging.md)

1. 바이두 넷디스크 또는 바이두 모바일 앱으로 화면의 QR 코드를 스캔하고 승인을 완료합니다.
2. 파일이나 폴더를 선택한 뒤 **다운로드**를 누릅니다. 폴더는 하위 구조를 유지하며, 파일별 진행 상태는 **다운로드** 페이지에서 볼 수 있습니다.
3. **설정**에서 저장 위치, 동시 다운로드 수, 파일당 연결 수, 테마를 바꿀 수 있습니다.

파일 검색·업로드·이동·복사·이름 변경·삭제, 공유 링크 생성·관리·저장, 바이두 클라우드의 오프라인 다운로드를 지원합니다. Windows에서는 저장된 로그인 정보를 DPAPI로 암호화합니다. 앱 설정은 `%APPDATA%\Pandre\settings.json`에 저장됩니다.

## 개발

```powershell
dotnet build src/Pandre.Desktop/Pandre.Desktop.csproj -c Release --no-incremental
dotnet run --project src/Pandre.Desktop/Pandre.Desktop.csproj -c Release
```

| 프로젝트 | 역할 |
| --- | --- |
| `Pandre.Core` | 바이두 HTTP 프로토콜, QR 로그인, 자격 증명 |
| `Pandre.Download` | aria2 프로세스 관리, 파일·폴더 다운로드 큐 |
| `Pandre.Desktop` | Avalonia 인터페이스, 화면 상태와 사용자 설정 |

바이두 API 명세와 관측 결과는 [개발 문서](docs/开发文档.md)에 있습니다. 작업 규칙은 [AGENTS.md](AGENTS.md)를 참고하세요.

Pandre는 바이두와 관계없는 독립 프로젝트입니다. 바이두 서비스 이용 약관을 준수해 사용하세요. 서버 정책에 따라 전송 속도와 기능이 달라질 수 있습니다.

## 감사의 말 (致谢)

- [OMSociety/Pandre](https://github.com/OMSociety/Pandre) — 원본 프로젝트
- [BaiduPCS-Go](https://github.com/qjfoidnh/BaiduPCS-Go) (Apache-2.0) — 바이두 인터페이스와 업로드 및 공유 저장 설계를 참고한 프로젝트
- [QuarkPanTool](https://github.com/ihmily/QuarkPanTool) (Apache-2.0), [QuarkPan](https://github.com/lich0821/QuarkPan) (MIT), [OpenList](https://github.com/OpenListTeam/OpenList), [AList](https://github.com/AlistGo/alist) (AGPL-3.0) — 원본 프로젝트의 프로토콜 설계 참고 자료
- [aria2](https://github.com/aria2/aria2/releases/tag/release-1.37.0) (GPL-2.0) — 별도 프로세스로 실행되는 다운로드 엔진. 배포본에 라이선스와 소스 배포 안내를 포함합니다.
- [Avalonia](https://github.com/AvaloniaUI/Avalonia) (MIT), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT), [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) (MIT) — 인터페이스와 아이콘
- [QRCoder](https://github.com/codebude/QRCoder) (MIT) — 원본 프로젝트의 QR 생성 라이브러리

## 라이선스 (License)

[GPL-3.0](LICENSE)
