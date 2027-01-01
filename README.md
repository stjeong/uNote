# uNote

텍스트 파일과 Markdown 파일을 탭으로 여는 Windows용 편집기입니다. 텍스트가 아닌 파일은 헥스 덤프로 보여 주고, 실행 파일(PE)은 구조를 해석해서 보여 줍니다.

## 주요 기능

### 텍스트 편집

- 여러 파일을 탭으로 엽니다. 이미 열린 파일을 다시 열면 그 탭으로 이동합니다.
- 파일을 여는 방법: 메뉴, 창으로 끌어다 놓기, 명령줄 인수(`uNote.exe a.txt b.md`).
- 프로그램은 프로세스 하나로 실행됩니다. 실행 중에 `uNote.exe`를 다시 실행하거나 **파일 > 새 창**을 고르면 EXE를 하나 더 띄우지 않고 같은 프로세스에서 새 창을 엽니다(명령줄에 적은 파일은 그 새 창에서 열고, 파일 없이 다시 실행하면 마지막으로 닫은 창의 탭을 그 새 창에 복원합니다. **새 창** 메뉴는 빈 창을 엽니다). 마지막 창을 닫으면 프로그램이 끝납니다. **파일 > 끝내기**는 모든 창을 닫고 프로그램을 끝내며, 다음에 시작하면 그때 열려 있던 창을 모두 제자리에 다시 띄우고 창마다 탭을 복원합니다.
- 인코딩을 자동으로 판별하고, 저장할 때 같은 인코딩과 줄 바꿈 형식을 유지합니다.
  - UTF-8, UTF-8 (with signature), UTF-16 (LE)/(BE)(BOM), 그 밖에는 시스템 ANSI 코드 페이지(예: CP949)
  - 상태 표시줄의 인코딩을 누르면 목록이 열려, 저장할 인코딩을 ANSI, UTF-8, UTF-8 (with signature), UTF-16 (LE), UTF-16 (BE) 중에서 고를 수 있습니다.
  - 줄 바꿈: CRLF 또는 LF
  - 기존 인코딩으로 표현할 수 없는 문자가 있으면 UTF-8로 저장하고 상태 표시줄에 알립니다.
- 붙여넣기는 항상 서식 없는 텍스트로 들어갑니다.
- 자동 줄 바꿈을 켜고 끌 수 있습니다.
- **도구 > 설정**의 "탐색기에서 텍스트 파일의 연결 프로그램으로 등록"을 켜면 `.txt`, `.md`, `.xml`, `.html`, `.xsl`, `.xslt` 파일의 "연결 프로그램" 목록에 uNote가 나옵니다(현재 사용자에게만 등록). 이미 여는 프로그램이 정해진 파일 유형의 기본 프로그램은 바꾸지 않습니다. 끄면 등록을 지웁니다.
- **도구 > 설정**의 "전각 문자 사용 안함"(기본으로 켜짐)은 편집기에서 입력기가 전자(전각)로 바뀌면 반자로 되돌립니다.
- 상태 표시줄 오른쪽 끝의 확대/축소 상자에 비율(%)을 입력하거나 100%, 125%, 150%, 175%, 200% 중에서 골라 편집기와 미리 보기의 글자 크기를 바꿉니다. `Ctrl`+마우스 휠로 바꾸면(10%씩) 그 비율이 상자에 나타납니다. 범위는 20%~500%입니다.
- 저장하지 않은 탭은 제목에 `*`가 붙고, 닫을 때 저장할지 묻습니다.
- 상태 표시줄에 커서 위치(줄, 열), 모드, 줄 바꿈 형식, 인코딩을 표시합니다.

### Markdown

`.md`, `.markdown` 파일에서 사용할 수 있습니다.

- **Markdown 서식** (`Ctrl+Shift+M`): 편집기 안에서 원본 텍스트에 서식을 입혀 보여 줍니다. 제목, 굵게, 기울임, 취소선, 링크, 인라인 코드, 코드 블록, 인용, 목록, 표를 구분해서 표시합니다. `#`, `**` 같은 기호는 흐리게 남아 있으므로 텍스트는 그대로 Markdown 원본이고, 계속 편집할 수 있습니다.
- **Markdown 미리 보기** (`Ctrl+Shift+P`): 편집기 오른쪽에 서식을 적용한 결과를 보여 줍니다. 브라우저 없이 프로그램이 직접 그립니다. 언어를 적은 코드 블록(` ```csharp ` 등)에는 그 내용을 클립보드로 복사하는 **복사** 버튼이 붙습니다. ` ```mermaid ` 코드 블록의 flowchart(`flowchart`/`graph`, 방향 TB·BT·LR·RL, subgraph, 연결선 글자)와 sequenceDiagram(`participant`/`actor`, 메시지 화살표, 활성화, `Note`, `loop`·`alt`·`opt`·`par`·`critical`·`break`·`rect` 블록, `autonumber`), stateDiagram-v2(상태와 전이, `[*]` 시작·끝, 상태 안의 상태, `<<choice>>`·`<<fork>>`·`<<join>>`, `note`, `direction`)는 그림으로 그리고, 그 밖의 다이어그램은 코드로 보여 줍니다. 그려진 다이어그램을 마우스 오른쪽 단추로 누르면 **PNG 파일로 저장**(2배 크기의 그림)과 **큰 그림으로 보기**(다이어그램만 200%로 보여 주는 별도 창, 스크롤 막대와 `Ctrl`+휠 확대/축소)를 쓸 수 있습니다. 다른 파일로 가는 링크(`[4회차](2026-12-26.md#예시로-보기)`)를 누르면 그 파일을 새 창에 열고 `#` 뒤에 적은 제목 위치를 보여 줍니다. 이미 열려 있는 파일이면 그 탭으로 갑니다. 제목의 id는 GitHub 방식(소문자, 공백은 `-`, 한글 유지)으로 만듭니다.
  - 입력을 잠시 멈추면 자동으로 갱신되고, 스크롤 위치는 유지됩니다.
  - 표, 작업 목록, 각주 등 Markdig 확장 문법을 지원합니다.
  - 문서 폴더 기준의 상대 경로 이미지를 표시합니다.
  - 링크는 기본 브라우저에서 열립니다. 문서 안의 스크립트는 실행되지 않습니다.

### 헥스 보기

NUL 바이트가 있는 등 텍스트로 볼 수 없는 파일은 읽기 전용 헥스 덤프로 엽니다.

- 한 줄에 16바이트씩, 오프셋·16진수·문자를 함께 표시합니다.
- 창 높이에 맞는 만큼을 한 페이지로 보여 주고, 현재 페이지만 파일에서 읽으므로 큰 파일도 바로 열립니다.
- 이동: `PageUp`/`PageDown`, `Home`/`End`, 마우스 휠, 아래쪽의 처음/이전/다음/마지막 버튼
- 페이지 번호나 16진수 오프셋을 입력하고 `Enter`를 누르면 그 위치로 이동합니다.

### PE 파일 구조 보기

`.exe`, `.dll`, `.sys` 파일이 올바른 PE 형식이면 왼쪽에 구조 트리가 함께 표시됩니다.

- 트리: DOS 헤더, NT 헤더(Signature, File Header, Optional Header), 섹션 헤더, 각 섹션과 그 안의 데이터 디렉터리, 인증서 테이블
- 노드를 선택하면 해당 부분을 필드 단위로 해석해서 파일 오프셋, 데이터, 설명, 값으로 보여 줍니다.
  - 해석하는 항목: 헤더, Export, Import, Import Address Table, Delay Import, 리소스, 예외 테이블(x64), 재배치, 디버그 디렉터리, TLS, Load Config, CLR 헤더, 인증서
  - 해석이 없는 부분은 그 범위만 헥스 덤프로 보여 줍니다.
- 해석 목록에서 줄을 선택하고 `Ctrl+C`를 누르면 탭으로 구분된 텍스트로 복사됩니다.

### 확장

.NET 클래스 라이브러리로 편집기 명령을 추가할 수 있습니다. 명령은 **확장** 메뉴 아래에 확장 이름으로 된 하위 메뉴에 나오고, 지정한 키로 실행됩니다. `Ctrl+M, 3`처럼 두 키를 차례로 누르는 조합도 쓸 수 있습니다.

```csharp
using uNote.Extensibility;

public sealed class MyExtension : IExtension
{
    // 이 확장이 동작할 파일의 확장자. 생략하면 "*"(모든 파일)입니다.
    public string FileExtensions => "txt";

    public void Initialize(IExtensionHost host)
    {
        // 선택한 텍스트를 <pre>로 감쌉니다.
        host.AddCommand("코드 영역 <pre>", "Ctrl+M, 3",
            editor => editor.SelectedText = "<pre>\n" + editor.SelectedText + "</pre>");
    }
}
```

- 프로젝트는 uNote 폴더의 `uNote.Extensibility.dll`을 참조합니다(`Private="false"`). 인터페이스는 `IExtension`(`Initialize`, `FileExtensions`), `IExtensionHost`(`AddCommand`, `ShowMessage`, `OpenFile`), `IEditor`(`FilePath`, `Text`, `SelectedText`, `SelectionStart`, `SelectionLength`, `Select`, `Save`)입니다.
- **확장 > 확장 관리**에서 설치된 확장의 이름, 버전, 경로를 보고 추가하거나 삭제합니다. "추가"로 DLL을 고르면 확장인지 확인한 뒤, 그 DLL이 참조하는 옆의 DLL과 함께 확장 폴더로 복사합니다. 이름을 누르면 설치된 폴더가 열립니다. 설치했던 원본 DLL이 더 새 버전이거나 더 나중에 빌드된 것이면 그 줄에 "업데이트" 버튼이 나옵니다.
- 직접 설치하려면 빌드한 DLL을 `%LOCALAPPDATA%\uNote\Extensions\<이름>\<이름>.dll`에 둡니다. 그 DLL이 쓰는 다른 DLL은 같은 폴더에 둡니다. `Extensions` 폴더에 DLL 하나만 바로 두어도 됩니다.
- uNote를 시작할 때 읽습니다. 실행 중에는 **확장 > 확장 다시 읽기**로 다시 읽을 수 있고, DLL 파일은 잠기지 않으므로 uNote를 켜 둔 채로 다시 빌드할 수 있습니다.
- 키: `Ctrl+Alt+P`, `F9` 같은 키 하나 또는 `Ctrl+M, 3` 같은 두 키. 첫 키에는 Ctrl이나 Alt가 있어야 합니다(기능 키는 제외). 둘째 키는 Ctrl을 누른 채로 눌러도 됩니다. 확장의 키는 uNote의 단축키보다 먼저 처리됩니다.
- `IExtension.FileExtensions`로 확장이 동작할 파일을 정합니다. `"*"`(기본값)는 모든 파일, `"txt"`는 `.txt` 파일, `"txt;md"`처럼 여러 개도 됩니다. 그 밖의 파일이나 아직 저장하지 않은 탭을 편집할 때는 그 확장의 메뉴가 비활성화되고 키도 동작하지 않습니다.
- 읽지 못한 확장은 **확장 > 읽지 못한 확장**에서 이유를 볼 수 있습니다.
- 확장은 uNote와 같은 권한으로 실행되는 코드입니다. 믿을 수 있는 것만 설치하세요.

### 업데이트

**도움말 > 최신 버전 업데이트**를 선택하면 GitHub의 최신 릴리스와 버전을 비교하고, 새 버전이 있으면 내려받아 설치합니다.

- zip으로 설치한 경우: 프로그램 폴더의 파일을 새 버전으로 바꾸고 uNote를 다시 시작합니다. 열려 있던 파일은 다시 열리고, 저장하지 않은 변경 내용은 먼저 저장할지 묻습니다. 프로그램 폴더에 쓸 수 있어야 합니다.
- MSIX로 설치한 경우: 새 패키지를 내려받아 Windows의 설치 창을 엽니다.

## 단축키

| 키 | 동작 |
| --- | --- |
| `Ctrl+T`, `Ctrl+N` | 새 탭 |
| `Ctrl+O` | 열기 |
| `Ctrl+S` | 저장 |
| `Ctrl+Shift+S` | 다른 이름으로 저장 |
| `Ctrl+W` | 탭 닫기 |
| `Ctrl+X` | 잘라내기. 선택한 것이 없으면 커서가 있는 줄 전체를 잘라냅니다. |
| `Ctrl+Tab`, `Ctrl+Shift+Tab` | 다음 탭, 이전 탭 |
| `Ctrl+Shift+T` | 현재 탭 강조 켜기/끄기(탭 색을 눈에 띄게) |
| `Ctrl+Shift+M` | Markdown 서식 켜기/끄기 |
| `Ctrl+Shift+P` | Markdown 미리 보기 켜기/끄기 |

탭을 마우스 가운데 버튼으로 클릭하면 닫히고, 오른쪽 버튼으로 클릭하면 닫기 메뉴가 나옵니다.

## 실행 환경

- Windows 10 이상
- [.NET 9 데스크톱 런타임](https://dotnet.microsoft.com/download/dotnet/9.0)
- PDF 보기에는 [Microsoft Edge WebView2 런타임](https://developer.microsoft.com/microsoft-edge/webview2/)이 필요합니다. Windows 11에는 기본으로 들어 있습니다. 미리 보기에는 필요하지 않습니다.
- HTML 파일 미리 보기는 브라우저 엔진 없이 HTML을 그리는 [TinyWebView](https://github.com/stjeong/TinyWebView)(`TinyWebView.exe`, 프로그램과 함께 배포)가 보여 줍니다. 스크립트, `<style>`과 외부 스타일시트는 적용되지 않고, 편집기와 함께 스크롤되지 않습니다.

고해상도 화면에서는 모니터별 DPI(PerMonitorV2)에 맞춰 표시되며, 배율이 다른 모니터로 창을 옮겨도 다시 맞춰집니다.

## 빌드

.NET 9 SDK 이상이 필요합니다.

```
dotnet build
dotnet run --project src
```

## 릴리스

`v1.2.3` 같은 태그를 푸시하면 GitHub Actions(`.github/workflows/release.yml`)가 빌드해서 GitHub Release에 두 파일을 올립니다. 태그는 `src/uNote.csproj`의 `<Version>`과 같아야 합니다.

| 파일 | 내용 |
| --- | --- |
| `uNote-<버전>-win-x64.zip` | 압축을 풀어 바로 실행합니다. .NET 9 데스크톱 런타임이 필요합니다. |
| `uNote-<버전>-x64.msix` | 설치 패키지입니다. .NET 런타임이 들어 있습니다. |

```
git tag v1.2.3
git push origin v1.2.3
```

Actions 탭에서 직접 실행하면 릴리스는 만들지 않고 실행 결과의 아티팩트로만 남깁니다. 같은 파일을 로컬에서 만들려면 `./package/Build-Package.ps1 -SelfSign`을 실행합니다(Windows SDK 필요).

### MSIX 서명

MSIX는 PC가 신뢰하는 인증서로 서명되어 있어야 설치됩니다.

- 저장소 시크릿 `MSIX_CERT_PFX_BASE64`(Base64로 인코딩한 `.pfx`)와 `MSIX_CERT_PASSWORD`가 있으면 그 인증서로 서명합니다.
- 없으면 빌드할 때마다 새로 만든 자체 서명 인증서로 서명하고, `uNote-<버전>.cer`를 함께 올립니다. 이 경우 설치할 PC에서 관리자 권한으로 `.cer`를 먼저 신뢰해야 합니다.

  ```
  Import-Certificate -FilePath uNote-1.2.3.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
  ```

## 프로젝트 구성

| 파일 | 내용 |
| --- | --- |
| `src/MainForm.cs` | 주 창: 탭, 메뉴, 상태 표시줄, 파일 열기와 저장 |
| `src/SettingsForm.cs`, `src/FileAssociation.cs` | 설정 창, 연결 프로그램 등록과 해제 |
| `src/EditorBox.cs` | 텍스트 편집기와 Markdown 서식 적용 |
| `src/MarkdownStyler.cs` | Markdown 서식 위치 분석 |
| `src/PreviewPanel.cs` | 미리 보기 패널. HTML 파일은 TinyWebView로 표시 |
| `src/HtmlView.cs` | Markdown, XML, JSON 미리 보기를 직접 그리는 컨트롤(레이아웃, 선택, 찾기) |
| `src/HtmlLite.cs` | 미리 보기용 HTML 파서 |
| `src/Mermaid.cs` | Mermaid flowchart 파서와 배치(노드 위치, 연결선 경로) |
| `src/MermaidSequence.cs`, `src/HtmlView.Sequence.cs` | Mermaid sequenceDiagram 파서, 배치와 그리기 |
| `src/MermaidState.cs` | Mermaid stateDiagram 파서(flowchart의 배치와 그리기를 사용) |
| `src/HtmlView.Diagram.cs` | 다이어그램을 PNG로 저장, 큰 그림 창 |
| `src/TextFile.cs` | 인코딩 판별, 텍스트 파일 읽기와 쓰기 |
| `src/HexView.cs` | 헥스 덤프와 페이지 이동, PE 탭 |
| `src/PeFile.cs` | PE 구조 읽기와 해석 |
| `src/Extensions.cs` | 확장 읽기, 설치와 삭제, 확장 명령과 키 |
| `src/ExtensionsForm.cs` | 확장 관리 창 |
| `extensibility/` | 확장이 참조하는 인터페이스(`uNote.Extensibility.dll`) |
| `src/Updater.cs` | GitHub 릴리스 확인, 다운로드, 설치 |
| `src/AboutForm.cs` | 정보 대화 상자 |
| `src/uNote.ico` | 프로그램 아이콘 |
| `package/` | MSIX 매니페스트와 로고, 릴리스 파일을 만드는 스크립트 |
| `.github/workflows/release.yml` | 릴리스 워크플로 |

사용한 라이브러리: [Markdig](https://github.com/xoofx/markdig), [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2), [TinyWebView](https://www.nuget.org/packages/TinyWebView)
