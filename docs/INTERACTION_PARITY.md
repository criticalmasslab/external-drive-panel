# 일반 드라이브·iPhone 공통 패널 조작 점검

기준: 2026-11-12 개발용 소스, HEAD `4573569c5070def89b9dbaf283013cb023a44863` 이후 미커밋 작업. 사용자 첨부 `8fbbe728-8284-4798-85aa-3deca73e8388/붙여넣은 텍스트.txt`의 요청을 기준으로 점검했다. 공식 설치본은 변경하지 않는다. 표의 구현 지원과 아래의 실제 실행 검증 범위는 구분한다.

| 분류·조작 | 일반 드라이브의 기존 기능 | 변경 전 iPhone 차이 | 개선 가능 여부·조치 결과 |
|---|---|---|---|
| 단일·Ctrl·Shift·CtrlShift 선택 | Extended 선택, 선택 그룹 드래그를 위한 클릭 지연 | drag가 기본 클릭을 처리하여 WPF 내부 Shift 기준점이 안정적으로 만들어지지 않음 | 양쪽 drag가 `PanelItemSelection` 재사용. 단일·Ctrl 토글·포함 범위·CtrlShift 합치기 동일 |
| 상세·아이콘·폴더 선택 | DataGrid/ListBox·마퀴 선택 | 파일 drag와 폴더의 입력 경로가 달랐음 | 폴더도 공통 클릭 정책 사용. 마퀴·빈 공간 해제는 기존 공통 구현 유지 |
| 현재 순서·정렬·보기 | 이름/날짜/크기/유형 헤더, 패널별 보기 | 페이지 복원과 미리보기 선택 연동이 range를 축소할 수 있음 | 화면 행 번호 대신 실제 ID anchor/current 유지. 정렬 후 ID 선택 복원은 FS에도 적용. 보기 전환 시 같은 선택 유지 |
| 검색·추가 페이지·Ctrl+A | 일반 드라이브 재귀 검색·최대5,000 결과. 현재 결과 전체 선택 | iPhone은 현재 폴더 모든 페이지 검색, 하위 제외. 탐색·표시 한도 존재 | 현재 표시된 결과만 선택. Shift/CtrlA로 추가 페이지/원본을 읽지 않음. 새 페이지 정렬·선택은 ID로 보존. 폴더/검색 전환 시 anchor reset. 부분 범위 안내 tooltip |
| 방향키·Shift 방향키 | WPF 기본 선택/이동 | native anchor와 프로그램 선택 복원의 상호작용 | 같은 controller가 상세 ↑↓·아이콘 좌우/행 이동·Shift 범위·CtrlShift 합치기·Home/End·CtrlA 처리. Ctrl 방향은 현재 위치만 이동 |
| Enter·Backspace·Alt 탐색 | 폴더 더블클릭·뒤/앞/상위/홈 버튼 | Alt가 `Key.System`으로 들어오는 경로 누락, Backspace 연결 없음 | 공통 패널 라우터로 파일/폴더 Enter와 Backspace/Alt←/Alt→/Alt↑ 연결. 버튼 활성 조건 재사용 |
| 검색 입력·포커스 | CtrlF, Enter 검색, ESC 해제 | Space·단축키가 텍스트 입력을 가로챌 위험 | TextBox/PasswordBox guard, 목록에 포커스가 있을 때만 Space. CtrlF는 검색 문자열 선택. 일반 텍스트 CtrlA/C/X/V 유지 |
| 미리보기 | 공통 QuickPreviewWindow, Space 열기/닫기·좌우·ESC | 요청 과정이 `RestoreSelection` 한 개를 호출해 다중 선택을 축소 | 공통 창 유지. 열기/선택 follow는 그룹 보존, 명시적인 미리보기 좌우만 현재 사진 선택으로 이동. batch follow는 1개로 합침. Space toggle·ESC 닫기 |
| 파일 열기 | 더블클릭/Enter로 Windows 연결 앱 | WPD에는 일반 경로가 없어 연결 앱에 경로 전달 불가 | iPhone은 기존 제한 미리보기. 이미지 코덱·지원하지 않는 형식은 안내. 필요하면 검증 복사 후 PC에서 열기 |
| CtrlC·복사 버튼·메뉴 | 실제 파일 클립보드·기존 파일 작업 | iPhone 가상 파일 클립보드는 구현되지 않음 | phone은 기존 복사 대상 선택 대화상자·크기/SHA256 검증 유지. Explorer CtrlV를 지원한다고 표시하지 않음 |
| 드래그 | 파일 경로 기반 Copy/Move·기존 drive 정책 | iPhone은 Shell 가상 descriptor/지연 IStream·Copy 전용 | transport 유지, 선택 전체 전달. 클릭 지연은 공통화. FS Ctrl로 해제한 항목을 drag 목록에 다시 추가하던 분기도 제거 |
| 우클릭 | Windows Shell 메뉴/기존 fallback·선택 그룹 보존 | phone은 경로가 없어 Shell 항목 메뉴를 직접 사용할 수 없음 | 기존 장치 메뉴·동일 툴바 사용. 열기/선택 복사/백업/새로고침/공식 앱 추가 준비/결과/진단 유지. 선택된 그룹 위 우클릭은 보존 |
| 변경·속성·안전 제거 | 실제 파일시스템 작업·Shell 속성·장치 제거 | WPD 읽기 전용·지원 검증 없음 | phone 삭제/F2/CtrlX/CtrlV/CtrlShiftN 명시 차단. 이름/잘라내기/붙여넣기/새 폴더/속성 변경/일반 드라이브 안전 제거 제한 유지 |
| 연결·성능·원본 보호 | 기존 FS 서비스/스레드 | WPD 전용 STA·세대·순차 reader 필요 | WPD 데이터 접근 계층은 이번에 수정하지 않음. generation/drain·Bulk off·수동 저장소 시작·idle release·viewport thumbnail/cache·검증 복사 유지 |

## 구현 근거와 한계

`PanelItemSelection`을 일반 `PanelFileDragSource`와 `PortableFileDragSource`가 같이 소유한다. 선택은 실제 표시 순서를 사용하며, 폴더와 파일을 같은 규칙으로 취급한다. `FileSystemEntry.Identity`의 WPD device/object ID를 일반 경로로 넘기지 않는다. 선택 기준은 두 보기 사이에서 공유하고, 유효하지 않은 기준은 현재 선택으로 대체한다. 읽지 않은 항목이 선택되었다고 표시하지 않는다. 별도 iPhone 탐색 UI나 원본 선복사는 추가하지 않았다.

`PanelListBox`/`PanelDataGrid`는 기존 WPF 컨트롤에서 protected 선택 transaction만 노출하는 작은 파생 클래스다. 화면/템플릿/기존 marquee/drag/파일 명령을 재사용하며, batch 동안 툴바·주소·미리보기를 행마다 다시 계산하지 않는다. 끝에서 한 번 갱신한다. 5,000개 제한 밖까지 자동 선택하거나 원본을 읽는 기능은 없다.

부분 목록에서 최신순은 아직 읽은 결과의 순서다. 이후 페이지의 새로운 사진이 앞에 들어올 수 있다. 선택된 ID는 보존하며, 다음 Shift 입력은 그 시점의 실제 화면 순서로 범위를 계산한다. CtrlA 선택 이후 자동으로 들어오는 다음 페이지까지 선택을 확대하지 않는다. 보기 변경의 선택은 보존하지만 서로 다른 보기의 정확한 픽셀 스크롤 오프셋은 동일하지 않다.

공통 미리보기의 단일 pump·최신 요청·64MiB 현재 파일 한도·다음 metadata 한 페이지·기기/폴더 무효화·임시 파일 정리와 코덱 안내는 유지했다. 다중 선택 변경 중의 중간 한 항목이 최종 선택을 덮어쓰지 않도록 했다. 폴더 더블클릭/Enter는 공통 탐색 동작이며 파일 더블클릭은 phone의 경로 제약 때문에 PC Shell 열기와 완전히 같지 않다.

원본 삭제 API, iPhone 이동/동기화 변경, 사진 보관함 직접 추가는 없다. iPhone 드래그는 외부에서 Move를 요청해도 Copy만 제공한다. 패널 목적지는 기존 검증 복사, Explorer/바탕화면은 스트림 제공과 최종 대상 저장 검증을 구분한다. 이번 요청에서 외부 대상의 실제 저장 완료를 새로 확인한 것으로 기록하지 않는다.

## 검증 과정

정식 `PortableMediaSmoke`에 `InteractionTests`를 통합했다. `--interactions-only`는 Details/Icon × FS/합성 phone에서 클릭·Ctrl·Shift·CtrlShift·키보드·정렬 anchor·보기·페이지·검색·열린 미리보기의 선택 보존·변경 단축키 차단·2,000개 선택을 검사한다. Modifier를 명시한 선택 정책 호출은 합성 검사이며 물리적인 Shift+마우스 클릭과 구분한다.

`--interactions-interactive`로 같은 정식 프로젝트의 실제 WPF 창 두 개를 띄웠다. computer-use의 실제 마우스 클릭·Shift+방향키·CtrlA 입력으로 두 패널의 상세 보기에서 1→2→3→전체(일반20개/phone128개), 아이콘 보기에서 1→2→3→전체를 관측했다. phone의 128개 선택 후 우클릭 메뉴에서도 128개 선택을 유지했고 변경 메뉴가 잠겨 있었다. UIA cache/geometry 오류는 새 screenshot 상태로 복구했다. 도구에는 modifier를 누른 상태로 클릭하는 API가 없어 실제 Shift+클릭/Ctrl+클릭·교차 프로세스 Explorer drag는 이번 GUI 범위에 포함하지 않는다.

초기 합성 검사에서 `Key` helper가 enum 이름을 가려 빌드에 실패해 `SendKey`로 고쳤다. photo-only fixture에도 movie 한 개가 있으므로 검색 기대 개수를10에서9로 정정했다. 범위 선택 수와 원본0요청 조건은 그대로 유지했다.

첫 전체 회귀는 `PanelAccessSmoke`에서 실패했다. 단독 반복과 HWND 진단으로 computer-use의 `0x80800A8` 창이 입력을 통과시키는 layered/transparent 오버레이인데도 가림으로 계산됨을 확인했다. `PanelRevealService`/`PanelRevealWindow`에서 두 스타일이 함께 있는 창만 제외했다. [Microsoft Window Features](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features)의 layered window mouse hit testing 근거를 따랐다. 정식 검사에 작은 클릭 통과 overlay를 추가하고 WPF 첫 render/cover close 전환을 완료한 뒤 steady tick을 측정한다. 초기 NOMOVE/NOSIZE·포커스 보존·steady0회·41/42px 경계 조건은 유지했다. 진단 임시 출력은 제거했다. 초기 실패 로그도 보존한다.

최종 실행 수치·실기기 범위·개발용 프로세스는 아래 완료 기록과 공식 이력 E072 이후에 기록한다. 사용자가 이전에 보고한 연결/재연결·Explorer 동시 접근·사진1개 복사 성공은 E065의 사용자 실기기1차 통과로 계속 유지하며, 이번 Codex의 물리적 재연결 검증으로 바꾸지 않는다.

## 완료 기록

- `scripts/Test-All.ps1`: **31/31 프로젝트 PASS**, `PortableMediaSmoke` **435개**(추가 조작44개 포함), 혼합 통합 **78개** PASS. 클립보드 변경 검사는 제외했다. 첫 회귀 실패는 `interaction-regression-initial-failure.log`, 수정 후 전체는 `interaction-regression.log`에 보존했다. 일반 파일 작업/메뉴/다중 선택/마퀴/미리보기·DPI/크기·기기 세대/취소·가상 스트림 Copy/검증/충돌/부분 실패·네이티브 Shell 처리기 검사를 포함한다. 이번 실제 Explorer GUI 드래그 성공을 뜻하지 않는다.
- `--device-interactions-check`: **실제 iPhone**의 현재 읽은128개 WPD ID로 Details/Icon의 Shift/Ctrl/CtrlShift/CtrlA 정책 모두 True. 새 preview 원본 stream 요청 없음·preview root empty·native session drain. 선택 정책 호출로 확인했으며 물리적인 modifier+마우스 입력이나 USB 재연결을 수행하지 않았다. `interaction-device-validation.log` 참고.
- 대량 선택의 합성2000개: 초기 개별 선택641.27ms/managed heap 증가2,624,784B. 최종 공통 transaction에서 CtrlA **8.61ms/1,467,816B**, Details 범위 **1.51ms**. 두 경우 모두 선택을 위한 metadata/원본 추가 요청0. 화면 렌더를 제외한 선택 처리 microbenchmark이며 실기기 읽기 속도와 구분한다.
- `scripts/Start-Development.ps1`: Release **경고0/오류0**, 로컬 개발용 실행 성공. PID **14528**, `src/ExternalDrivePanel/bin/publish-development/ExternalDrivePanel.exe --development`, 제목 **External Drive Panel — 개발용**, Responding=True. 공식 배포·설치 생성·버전 변경·자동 업데이트 없음. 이전 개발 인스턴스는 회귀 조사 중 정상 종료 명령으로 정리했으며 강제 종료하지 않았다.
- Git HEAD **4573569c5070def89b9dbaf283013cb023a44863** 유지. 기존 변경 보존·이번 작업 미커밋. `git diff --check` PASS. 공식 이력은 **E001~E071 보존·E072~E078 추가·총78건·다음E079**, 기존6개 시트/A:P와 사용자 편집을 보존한다.

합성2048개/760×600/Icon48·warmup1+측정3 중앙값 비교는 다음과 같다. 기존 `performance/iphone-usability-release.json`과 이번 `performance/iphone-interactions-release.json`의 실제 수치이며 **실제 iPhone 성능 측정이 아니다**.

| 지표 | 이전 | 이번 |
|---|---:|---:|
| 첫 파일(ms) | 142.63 | 85.62 |
| 첫 화면 썸네일(ms) | 773.75 | 950.19 |
| 폴더 전환 첫 표시(ms) | 37.68 | 344.21 |
| managed heap 증가(B) | 3,704,872 | 3,705,808 |
| peak working set 증가(B) | 14,786,560 | 19,369,984 |
| 최대 UI pulse gap의 run별 중앙값(ms) | 205.84 | 101.40 |
| 첫 화면 썸네일 요청 수 | 19 | 23 |
| metadata 요청 / 원본 다운로드(B) | 256 / 0 | 256 / 0 |

선택 처리 비용은 줄었지만 이 목록 벤치마크에서는 **썸네일·폴더 전환 지연과 peak working set 증가가 남았다**. 첫 측정의 첫 화면 중앙값1,063.03ms·폴더97.28ms와도 변동이 크다(`iphone-interactions-first-pass-release.json`). 재측정 도중 빌드/개발앱 시작이 겹친 표본은 최종 비교에서 제외하고, 빌드 종료·개발앱 준비 후 측정을 다시 완료했다. 최종 폴더 표본은158.31~560.69ms다. 비격리 desktop의 렌더/스케줄링 영향과 코드 영향은 분리하지 못했으므로 읽기 성능 개선이나 무회귀를 주장하지 않는다. WPD 접근 코드는 변경하지 않았으며 cache256·동시 thumbnail2·2MiB 제한·초기 metadata budget·원본0은 유지한다. 실제 기기 장기 조작/폴더 전환·Explorer 공존과 다양한 HEIC/동영상은 현장 확인 및 별도 원인 분리가 필요하다.

## 저장 공간·배포

독립 PoC·추가 패키지·대용량 미디어를 만들지 않았다. GUI fixture는 7B 파일20개(140B), 사진 fixture는 기존118B PNG를 재사용한다. 정식 검사 종료 시 고유 임시 폴더를 정리한다. 테스트/문서/소형 로그·JSON은 후속 회귀 근거로 보존한다.

과거 삭제가 차단된 `tests/PortableMediaSmoke/bin,obj`, 임시 WPD 헤더210,112B·중복 성능 JSON3,164B·빈0B drag 폴더는 재삭제하거나 우회하지 않는다. build 디렉터리는 정식 테스트 실행에 재사용한 산출물이므로 크기가 변할 수 있다. 사용자 원본·Git 관리 파일·공유 캐시·다른 프로젝트는 정리하지 않는다. 공식1.0.9·설치 프로그램·릴리스·자동 업데이트는 변경하지 않는다.

이번 정식 테스트 재사용 후 PortableMediaSmoke의 bin/obj 합계는 **53,214,601B**다. 임시 fixture는 정상 정리했고, 과거 삭제 차단 경로는 건드리지 않았다. 최초/최종 소형 성능 JSON은 변동 비교 근거로 보존한다.
