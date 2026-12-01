# 선택된 이름 재클릭으로 이름 바꾸기

2026-12-01 개발용 변경. 기존 공통 패널과 Windows Shell 이름 변경을 사용한다. 공식 버전1.0.9·설치 프로그램·자동 업데이트는 변경하지 않는다.

| 조작 | 일반 드라이브 Details / Icon | iPhone 공통 패널 |
|---|---|---|
| 첫 클릭 | 기존 단일/다중 선택 | 기존 선택 유지 |
| 선택된 항목의 이름 재클릭 | 한 항목만 선택된 상태에서 이름 텍스트를 단일 클릭하면 인라인 편집 | 읽기 전용, 편집 없음 |
| 빠른 더블클릭 | 기존 파일 열기/폴더 진입 | 기존 사진 미리보기/폴더 탐색 |
| Ctrl/Shift·다중 선택·드래그·우클릭·방향키 | 편집 예약 취소. 기존 조작 유지 | 기존 조작 유지 |
| F2·이름 변경 버튼·항목 메뉴 | 단일 항목은 같은 인라인 편집. 기존 다중 항목 일괄 변경 대화상자는 유지 | 기존 제한 유지 |
| Enter / ESC / 포커스 이탈 | Enter 확정. ESC 취소. 포커스 이탈은 파일 변경 없이 취소 | 편집 진입 없음 |

파일은 확장자를 제외한 이름을 기본 선택하고 폴더는 이름 전체를 선택한다. 편집 중 Space/방향키/CtrlA/Enter가 파일 미리보기·선택·열기로 전달되지 않도록 공통 입력 처리기를 구분한다. 편집 입력창 안의 더블클릭도 파일 열기로 전달하지 않는다.

`InlineRenameController`는 기존 이름 TextBlock에만 작은 편집 Adorner를 표시한다. 첫 클릭은 선택 처리에 그대로 맡기고, 재클릭 후보는 마우스가 떼어진 후 **GetDoubleClickTime()의 현재 Windows 간격 전체**를 기다린다. 다음 클릭, 더블클릭, 시스템 drag threshold 이상의 움직임, 키보드, 다른 선택, 스크롤·보기 전환·컨트롤 해제·창 비활성화 시 예약을 취소한다. 화면 행 번호나 짧은 고정 지연을 사용하지 않는다. 실제 GUI 검사 환경의 설정은500ms였으며 OS 설정을 변경하지 않았다.

`FileCommandBar.RenameSingleAsync`가 기존 `ShellFileOperations.ValidateName`과 Windows `IFileOperation.RenameItem`을 사용한다. 중복 목적지는 먼저 차단하고 파일/폴더·드라이브 루트·존재 여부를 검사한다. 확장자 변경은 기존 확인을 유지한다. 확인 뒤 경합이나 장치/권한/공유 오류는 기존 Shell 처리와 예외 안내를 따르며 성공으로 표시하지 않는다. 오류가 반환되면 입력 내용을 유지하여 수정/취소할 수 있다. 포커스 이탈 시 자동 확정하지 않는 정책은 기존 이름 변경 대화상자가 명시적 확인을 요구하는 방식에 맞췄다.

편집 중 파일 감시 갱신은 기존250ms timer에 한 건으로 보류하고 종료 후 재개한다. 성공 후 공통 재조회·정렬·즐겨찾기 경로 갱신과 새 경로 선택을 연결했다. 검색은 현재 질의를 다시 실행하고 새 이름이 여전히 조건에 맞으면 선택을 복원한다. 조건에서 벗어나면 결과에서 사라지며 존재하지 않는 항목을 선택하지 않는다. 이름 변경 중 탐색한 폴더가 변경된 폴더 안이라면 현재 경로도 새 위치로 매핑한다.

## 검증과 수정 과정

기존 `WindowsShellSmoke` 프로젝트에 `InlineRenameTests`를 통합했다. 단독 실행은 `dotnet run --project tests/WindowsShellSmoke -c Release -- --inline-only --no-clipboard`다. 독립 PoC나 추가 패키지는 없다.

최종 추가 **63개 검사**는 두 보기의 실제 Shell 파일/폴더 이름 변경·내용 보존·새 경로 선택·F2/Enter/ESC·포커스 취소·잘못된 이름·중복 파일 보호·감시 갱신 보류/재개·검색 결과/선택을 확인한다. 권한 부족(0x80070005)과 공유 위반(0x80070020)은 rename 비동기 경계에서 주입해 입력/원본 보존을 확인했다. 실제 사용자 드라이브 ACL을 바꾸거나 파일을 강제로 잠가 Windows 오류창을 조작한 검사는 아니다.

초기 routed Enter가 TextBox 처리로 가려지는 실패를 확인해 handled 이벤트도 수신하도록 했다. 실제 GUI에서는 기존 `ItemContextMenuBuilder.OnKeyDown`이 이미 처리된 Enter와 텍스트 포커스를 무시하고 선택 항목 열기를 실행하는 추가 결함을 발견했다. 임시 stack trace로 해당 호출을 확인하고 `e.Handled`·TextBox/PasswordBox·인라인 편집 상태를 검사하도록 고쳤다. 공통 탐색/미리보기/선택 처리기도 편집 상태에서 단축키를 가로채지 않는다. 오류를 숨기거나 폴더 진입을 정상 이름 변경으로 간주하지 않았으며 진단 출력은 최종 소스에서 제거했다.

상세 보기의 한 줄 편집을 기존 label의 NoWrap 정책에 맞추는 최종 보완 뒤, 긴 이름의 TextBox 내부 horizontal scroll을 목록 scroll로 잘못 취소해 후속 검사에서 실패했다. 현재 셀/포커스를 명시하고 내부 editor에서 시작한 ScrollChanged는 제외했다. 목록을 실제로 스크롤하면 기존 취소 정책을 유지한다. 최종63개 검사에 내부 스크롤 후 편집 유지 조건을 포함해 재실행했다. 실패 로그는 `inline-rename-targeted-initial-failure.log`, 최종은 `inline-rename-targeted.log`에 보존한다.

수정 후 `--rename-interactive`의 실제 WPF GUI에서 다음을 관찰했다.

- Icon: `메모.txt` 첫 클릭 선택 → 이름 재클릭 → 현재 시스템 간격 뒤 basename 편집 → `GUI-icon.txt` Enter 확정. 확장자·10B 내용 보존과 원래 목록/선택 유지.
- Details: `한글 폴더` 첫 클릭 → 이름 재클릭 → 전체 이름 편집 → `GUI-folder` Enter 확정. 세 항목이 있는 원래 폴더 목록을 유지했다.
- Details에서 `GUI-folder`의 **빠른 더블클릭**은 빈 폴더로 진입했다. 편집이 시작되지 않았다.
- 뒤로 돌아와 `GUI-icon.txt`를 F2로 편집하고 `CANCEL-ONLY`를 입력한 뒤 ESC. 원래 이름을 유지하고 해당 파일은 생성하지 않았다.

GUI 파일 fixture는 텍스트10B+기존 합성 PNG68B=78B와 빈 폴더다. 자동 검사는 고유 임시 root를 종료 시 정리한다. 사용자 원본·사진 보관함·동기화·공유 캐시는 변경하지 않는다. 이전 삭제 차단 경로는 재삭제하거나 우회하지 않는다.

iPhone에는 controller를 생성하지 않으며 공유 템플릿의 이름 표시만 사용한다. WPD 읽기·전용 STA/세대/drain·thumbnail/cache·검증 복사·Copy 전용 가상 IStream은 수정하지 않았다. 이번 iPhone 회귀는 합성과 혼합 통합 범위로 구분하고, 물리적 기기 조작은 새로 통과했다고 주장하지 않는다.

## 사용자 후속 실기기 보고

이번 요청에서 사용자는 **이전에 실제 iPhone 사진 약70장을 Windows로 드래그 복사하는 데 성공했다**는 결과를 개발이력에 반영하도록 지시했다. 기존78건에 해당 약70장 보고가 없음을 확인했다. E079에 후속 사용자 실기기 보고로 추가하며, 실제 수행일·정확한 목적지 프로그램·파일 형식·Codex 직접 검증·목적지 해시 검증은 미확보다. 보고일은2026-12-01이며 실제 수행일로 꾸미지 않는다. 과거 미검증 기록은 지우지 않는다.

최종 전체 회귀·개발용 프로세스·정리 결과는 완료 기록과 공식 개발이력에 갱신한다. 기존 Git 변경은 보존하며 커밋·공식 배포를 수행하지 않는다.

## 완료 기록

`scripts/Test-All.ps1` 전체 **31/31 프로젝트 PASS**(당시 inline61개 포함), PortableMediaSmoke **435개**·혼합 패널 통합 **78개** PASS. 클립보드 변경 검사는 제외했다. 최종 긴 이름/내부 스크롤 보완 뒤 영향받는 `WindowsShellSmoke --inline-only --no-clipboard`의 **63개 검사**를 다시 통과했다. 전체 로그는 `inline-rename-regression.log`에 보존한다. 실제 iPhone 사진 전송/USB 재연결을 이번에 다시 수행한 것은 아니다.

수동 GUI의 고유 임시 root6개는 정상 종료 뒤 모두 없어졌음을 별도로 확인했다. 대용량 미디어·독립 PoC·패키지 설치는 없고 기존 정식 검사·빌드 산출물과 소형 문서/로그만 보존한다. 과거 삭제 차단 build/헤더/JSON/빈 폴더는 재삭제하거나 우회하지 않았다. 공식 이력은 E001~E078을 보존하고 E079~E084를 추가하며 총84건·다음E085다.

최종 `scripts/Start-Development.ps1` 성공. Release 경고0/오류0, `publish-development/ExternalDrivePanel.exe --development`, PID9472·제목 `External Drive Panel — 개발용`·Responding=True 확인. 설치본/릴리스 버전1.0.9·자동 업데이트 미변경. HEAD `4573569c5070def89b9dbaf283013cb023a44863`·기존 변경 보존·이번 작업 미커밋, `git diff --check` PASS. PortableMediaSmoke bin/obj는 기존 정식 산출물을 재사용한 뒤53,233,193B이며 삭제 차단 경로를 정리하려 하지 않았다.

## Details 이름 편집 높이 수정 (E085~E087)

2026-12-01 후속 요청. 이 대화에 첨부 스크린샷은 전달되지 않아 해당 이미지와의 직접 대조는 수행하지 않았다. 정식 WindowsShellSmoke의 고유 임시 폴더에 긴 한글 이름(폴더76자/파일80자)을 만들어 같은 행 넘침을 재현했다.

| 실제 WPF 계측(DPI1.50, DIP) | 수정 전 | 수정 후 |
|---|---:|---:|
| 행 높이 | 24 | 24 |
| 원래 파일명 한 줄 높이 | 16 | 16 |
| 편집 TextBox 높이 | 22 | 16 |
| 행 안의 편집창 위 / 아래 | 4 / 26 | 4 / 20 |
| 이름 시작 x | 26 | 26 |

원인은 중앙 정렬된 작은 TextBlock을 Adorner 기준으로 삼으면서 TextBox 최소 높이22와 padding을 적용하고, 오류 TextBlock까지 세로 StackPanel에서 무제한 높이로 측정한 것이다. Details는 이름 셀 자체를 Adorner 기준으로 삼고 기존 파일명 위치/내용 영역을 변환하여 배치한다. 실제 label 한 줄 높이로 Height/MaxHeight를 제한하고 MinHeight/padding/margin을 제거한다. 행 경계도 clip한다. 긴 이름은 NoWrap·숨겨진 수평 스크롤/수직 스크롤 비활성으로 처리한다.

Details 오류 안내는 행 레이아웃을 키우지 않는 별도 Tooltip으로 표시하고 취소/종료 시 닫는다. 오류가 없을 때 빈 tooltip이 뜨지 않도록 오류 시점에만 연결한다. Icon은 기존 label 기준·최소22·Wrap·오류 표시 배치를 유지한다. F2/Enter/ESC/더블클릭 시간·Ctrl/Shift·확장자 확인·실제 Shell 이름 변경 로직은 바꾸지 않았다.

검증:

- `WindowsShellSmoke --no-clipboard`: 신규 높이 **28개**와 기존 이름 변경 **63개**, 네이티브 Shell 검사가 통과했다. 실제 편집창/행/셀 좌표, 한 줄 높이·좌우 영역·내부 수평 offset(폴더383.84/파일400.31 DIP), 오류 안내 후 크기, ESC와 실제 긴 폴더 변경, Icon 배치를 검사했다.
- `ItemMenuSmoke --no-clipboard`, `DriveSearchSmoke`, `QuickPreviewSmoke`, `ResponsiveIconsSmoke` PASS. `PortableMediaSmoke --usability-only` **31개** PASS. 이번 전체31개 프로젝트를 다시 실행했다고 주장하지 않는다. 상세 로그는 `inline-height-regression.log`, 수정 전/후 높이는 `inline-height-before.log` / `inline-height-after.log`에 보존한다.
- 실제 WPF GUI: 긴 한글 폴더 이름 재클릭, 다음 행을 침범하지 않는 한 줄 편집, Home/End의 앞/뒤 수평 이동, `_GUI확인` 접미사 입력과 Enter 확정, F2 재진입·긴 입력 후 ESC로 원래 이름 유지, Icon의 기존 F2 편집/ESC를 확인했다. 원본 기기나 사용자 폴더는 사용하지 않았다.

검사 작성 중 `ScrollToEnd()`를 수평 이동으로 오인해 offset0 조건에 실패한 것은 검사 방법을 `ScrollToHorizontalOffset`으로 교정했다. 실제 GUI Home/End도 별도 확인했다. 회귀 runner의 존재하지 않는 MultiSelectionSmoke 지정은 실제 ItemMenuSmoke로 교정해 나머지를 실행했고 이미 통과한 WindowsShellSmoke는 중복 실행하지 않았다.

독립 PoC·대용량 미디어·추가 패키지 없음. GUI fixture는 기존78B 파일과 빈 긴 폴더이며 종료 뒤 해당 고유 root가 없어졌음을 확인했다. 자동 높이 fixture의 추가 텍스트는14B이고 각 정식 검사 root와 함께 정리했다. 이전 삭제 차단 경로는 재시도/우회하지 않는다. E001~E084 보존·E085~E087 추가·총87건·다음E088. 공식 배포·설치 생성·앱 버전 변경은 수행하지 않는다.

## Icon 이름 편집 영역 수정 (E088~E090)

2026-12-01 후속 요청. 첨부 이미지 파일은 이 대화에 보이지 않아 원본 스크린샷 직접 비교는 수행하지 않았다. 기존 WindowsShellSmoke에 긴 한글 파일/폴더와 인접 아이콘 검사를 통합했다. 125% 배율·아이콘16에서 기존 caption은 46.4×32 DIP인데 편집창이 79.33×181.56 DIP(11줄)로 커지는 것을 실제 WPF에서 재현했다. 원인은 최소너비80과 무제한 높이 측정이며 오류 문구도 세로 배치에 포함되어 있었다.

Icon 편집창은 파일명 TextBlock의 실제 RenderSize에 Width/MaxWidth·Height/MaxHeight를 맞추고 최소크기/padding을 제거하며 경계를 clip한다. 기존 가운데 정렬과 여러 줄 Wrap을 유지하고, 숨겨진 내부 세로 스크롤로 긴 이름의 앞/뒤를 편집한다. 수평 스크롤은 비활성화한다. 오류 안내는 Details와 같은 별도 tooltip으로 표시하고 취소/종료 시 닫는다. 타일 템플릿·아이콘 크기·간격·선택 영역·WrapPanel 배치를 수정하지 않았다. Details의 셀 기준 한 줄16DIP/내부 수평 스크롤은 유지한다. OS doubleclick 간격·F2/재클릭/Enter/ESC/CtrlShift·확장자·Shell rename/감시/검색 처리도 변경하지 않았다.

이번 실행 결과:

- `dotnet run --project tests/WindowsShellSmoke -c Release -- --no-clipboard` PASS. Icon 실제 모니터125%/150% × 아이콘16/32/64 × 파일/폴더8개로 48개 편집 상황을 검사했다. 1,056개 확인은 시작/포커스·caption 경계·모든 인접 아이콘과의 겹침·타일 좌표 불변·내부 세로 offset·오류 크기/tooltip 종료·ESC 원본 보호를 포함한다. editor와 caption의 위치/너비/높이가 일치하며 높이는32DIP다. viewport보다 긴 Wrap 라인이 존재하고 offset>0 및 앞부분으로 복귀해도 편집 상태가 유지된다.
- 같은 실행에서 Details 높이28개·기존 이름 변경63개·실제 Shell 메뉴/복사/이름 변경/감시 회귀 PASS. Details 행24DIP·editor16DIP·top4/bottom20이며 한 줄 수평 스크롤 정상. 클립보드 변경 검사는 `--no-clipboard`로 제외했다.
- `ItemMenuSmoke --no-clipboard`, `DriveSearchSmoke`, `QuickPreviewSmoke`, `ResponsiveIconsSmoke` PASS. CtrlShift/사각 선택·보기 전환·메뉴·검색/선택 갱신·미리보기·125%/150%의 아이콘 크기와 타일 배치를 검증했다. 검색 symbolic-link 검사는 OS 권한이 없어 조건부 미실행이었다. 전체 검사 모음 및 실제 iPhone은 이번에 실행하지 않았다.
- 실제 GUI `WindowsShellSmoke --rename-icon-interactive`: 긴 한글 폴더 재클릭/F2로 여러 줄 편집, Ctrl+Home/End와 마우스 휠 내부 스크롤, 인접 아이콘 경계 유지, `_GUI확인` 추가 후 Enter 확정 확인. F2 재진입·임시 `_취소검사` 입력 후 ESC에서 변경 없음, Details 한 줄 F2 편집과 Icon 복귀, 다른 인접 아이콘 편집, 일반 폴더 doubleclick 진입도 확인했다. 디스패처의 실제 편집/키보드 포커스 상태를 fixture에서 함께 기록했다. [GUI 캡처](inline-icon-gui.jpg)는 인접 두 번째 아이콘의 파일명 영역 안 편집 모습이다.

검사 추가 과정의 Key 메서드/enum 이름 충돌은 완전수식 이름으로 수정했다. watcher가 교체한 컨테이너를 이웃으로 오인하거나 분리된 Visual 변환을 시도한 검사 실패는 현재 컨테이너/실제 label의 상위 타일을 사용하도록 수정했다. 수정 후 전체 WindowsShellSmoke와 영향 회귀를 다시 실행해 PASS를 확인했다. 재현·최종 결과는 `inline-icon-before.log`, `inline-icon-after.log`, `inline-icon-regression.log`, `inline-icon-affected.log`, GUI 포커스는 `inline-icon-gui.log`에 보존했다.

독립 PoC·추가 패키지·대용량 미디어 없음. 자동 Icon fixture 추가 텍스트는72B, GUI는 기존78B와 빈 폴더를 사용했다. 두 GUI 고유 임시 root는 종료 후 없어졌음을 확인했고 정식 검사는 자체 scope를 정리했다. 정식 테스트 빌드/재사용 이미지·작은 검증 캡처/로그와 이력 백업만 보존한다. 이전 삭제 차단 경로는 재시도/우회하지 않았다. E001~E087 보존·E088~E090 추가·총90건·다음E091. 확인한 배율125%/150% 외 모든 DPI/테마·물리적 iPhone 조작은 미검증이다.

최신 개발용은 scripts/Start-Development.ps1로 재빌드·재실행했다. Release 경고0/오류0, publish-development/ExternalDrivePanel.exe --development PID24592. 앱 버전1.0.9·공식 배포/설치 생성/자동 업데이트 미변경·기존 Git 변경 보존·미커밋. 실행 로그는 inline-icon-development-start.log에 보존한다.
