# External Drive Panel 1.1.0 릴리스 검증

2026-12-01 사용자 명시적 정식 배포 요청. 기존 공개 버전/태그는1.0.9, 다음 충돌 없는 정식 버전은1.1.0이다. 공개 저장소와 업데이트 주소는 https://github.com/criticalmasslab/external-drive-panel 이며 새 채널을 만들지 않는다.

## 후보 및 소스 범위

기준 HEAD4573569 이후 미커밋 소스를 보존·검토하고 iPhone 공통 패널/WPD 읽기 전용/가상 파일 Copy 드래그, 수동 크기 보존, 공통 선택/미리보기, 인라인 이름 변경과 Details/Icon 경계 보완을 포함한다. 앱/패키지 식별자 ExternalDrivePanel, 아이콘, 사용자 설정 경로와 스키마1, Velopack1.2.161 및 Windows x64/.NET10.0.13 런타임 정책은 유지한다. 개발용 진입점은 명시적 --development 때만 활성화된다. 기존 bounded 수동 성능 진단은 지원 기능이며 합성 fixture·Smoke 실행 파일·로그·설정·개발이력은 설치 패키지에 넣지 않는다.

## 검증 구분

로컬 최신1.1.0 Release 빌드 및 전체31개 Smoke 프로젝트와 PortableMediaSmoke 혼합 패널 추가 실행을 수행한다. 과거 결과를 이번 PASS로 대체하지 않는다. 클립보드 상태를 보존하기 위해 ItemMenu/WindowsShell의 클립보드 변경 검사는 제외한다. 디스크 원본 변경·실제 iPhone 사진 삭제/쓰기·실사용 설치본 변경은 수행하지 않는다. 사용자 실기기 USB 재연결/다중 선택/약70장 사진 복사 보고는 기존 E079 등과 구분한다.

기존 Windows 릴리스 CI를 재사용한다. 공개 전 validate_only 실행은 실제1.0.9 설치/시작·UI 접근, 후보 로컬 feed 다운로드/무결성, 실제 교체/재시작/설정 보존, 신규 설치/제거와 패키지 검사를 수행한다. 이후 정식 태그 실행은 같은 검사를 거쳐 게시한다. 게시 뒤에는 격리된 GitHub Windows 환경에 원래1.0.9 설치본을 다시 설치하고, **원본 앱의 변경 없는 GithubSource**가 공개 패키지를 다운로드한 후 실제 하단 버튼/확인창으로 업데이트·재시작하는 경로를 검사한다. 기존 사용자 PC의 설치본과 설정을 사용하지 않는다. 공개 후 검증이 실패하면 후보를 prerelease로 전환하고 이전 stable을 latest로 복원한다. 태그/파일을 조용히 덮어쓰지 않는다.

파일 작업 대기/저장 실패/취소/중복 클릭 정책은 정식 UpdatePromptSmoke의 실제 WPF+주입 backend 검사와 공개 원본 앱의 설치/재시작 경로를 구분해 기록한다. 새 강제 업데이트를 추가하지 않는다.

## 상태

**정식 배포 완료.** 공개 시각2026-12-01 03:50:44 UTC / 12:50:44 KST. 릴리스 소스 커밋 `8d73152ac24ac6705e6ef380d1b71efe9524ceac`, 태그 `v1.1.0`이다. [공식 릴리스](https://github.com/criticalmasslab/external-drive-panel/releases/tag/v1.1.0)는 공개 stable/latest이며 기존 채널을 유지한다.

- 최신 Release 경고0/오류0. `scripts/Test-All.ps1`의 **전체31개 Smoke**와 추가 혼합 패널 검사 PASS(클립보드 변경 제외).
- PortableMediaSmoke 합성435개, 혼합 패널78개. 합성payload8,672B이며 실제 기기 전송을 새로 실행한 것으로 주장하지 않는다.
- 인라인 Icon48상황/1,056확인·Details28·기존 이름변경63 PASS. 고정 비율35개 모델·WPF 저장/복원, 파일 작업·무결성·원본 보호, UpdatePrompt의 실제 WPF 취소/작업 대기/저장/재시작/실패 복구도 PASS.
- [공개 전 CI](https://github.com/criticalmasslab/external-drive-panel/actions/runs/46570808916): 후보 패키지/버전/PE x64/원본 exe hash/nuspec/feed·필수 WPF DLL/라이선스·불필요 자료 제외·SHA1/SHA256 PASS. 원래1.0.9 설치/시작/UI 접근과 후보 feed를 이용한 실제 교체/재시작/설정 byte hash 보존·신규 설치/제거 PASS.
- [정식 태그 CI](https://github.com/criticalmasslab/external-drive-panel/actions/runs/46571215228): 위 검사 재통과 후 게시. **원래1.0.9 앱**의 변경 없는 GithubSource·토큰 없는 공개 다운로드·실제 RestartButton/IDYES 확인창·v1.1.0 재시작과 설정/표시 선호/화면 영역/장치 등록/순서/즐겨찾기 의미 비교 PASS. 다운로드만으로 강제 설치하지 않음도 확인. 별도 Velopack 공개 feed/다운로드 검증 PASS. 롤백은 실행하지 않았다.
- 로컬 익명 HTTP로 latest가v1.1.0인지 확인하고 공개6개 asset을 직접 내려받아 API digest·파일 크기·공식 SHA256SUMS와 대조했다. 모두 일치했다.

첫2회 비공개 preflight 실행은 감사 규칙 보완을 위해 취소했다. SDK ProductVersion의 `+commitSHA`를 정상 SemVer metadata로 인정하고 WPF 필수 native DLL5개를 명시적으로 허용한 것이다. 앱 core버전1.1.0은 그대로이며 제품 회귀 실패로 기록하지 않는다. 관련 수정 커밋은 `ea463d4`, `8d73152`, 최초 통합 커밋은 `06e2c2e`다. 이후 공개 전/정식 태그 CI가 모두 성공했다.

## 공개 파일

| 파일 | 크기(B) | SHA-256 |
|---|---:|---|

| [assets.win.json](https://github.com/criticalmasslab/external-drive-panel/releases/download/v1.1.0/assets.win.json) | 226 | f875c784a6f1186fd564ec2d221dace4b3438e1b9c50c80165bf1f61ea7aaf2b |
| [ExternalDrivePanel-1.1.0-full.nupkg](https://github.com/criticalmasslab/external-drive-panel/releases/download/v1.1.0/ExternalDrivePanel-1.1.0-full.nupkg) | 79398722 | 84553b2242e5cc040327f4311b19ba34983d98ded19bc72ac983a8364e9dcc90 |
| [ExternalDrivePanel-win-Setup.exe](https://github.com/criticalmasslab/external-drive-panel/releases/download/v1.1.0/ExternalDrivePanel-win-Setup.exe) | 86921026 | c43998cb35d48d55368c0b8d0603b0dd52f5c60c607c0026ad1b90a2ff9c59da |
| [RELEASES](https://github.com/criticalmasslab/external-drive-panel/releases/download/v1.1.0/RELEASES) | 88 | d32a8412f5f94ac8050811c7aa96460eed10138c8dc7b9281914d216817bf728 |
| [releases.win.json](https://github.com/criticalmasslab/external-drive-panel/releases/download/v1.1.0/releases.win.json) | 270 | cb5a1d775d577ea0ab5c98f9f6131bc66d136c7f459544f7bf1f26d5a6661500 |
| [SHA256SUMS.txt](https://github.com/criticalmasslab/external-drive-panel/releases/download/v1.1.0/SHA256SUMS.txt) | 447 | 5b7984b9af00d576778627bf77483493dff749c4eafe19648c995f0b32c045f6 |

필수 공개 파일6개만 `dist/releases/1.1.0`에 보존했다(166,320,779B, 약158.6MiB). 중복 로컬 패키지를 별도로 빌드하지 않고 GitHub CI의 정식 빌드를 재사용했다. 테스트 임시 fixture는 각 정식 검사가 정리했다. 기존 빌드 캐시/공유 캐시/유일 안정본/사용자 자료 및 과거 삭제 차단 경로는 제거하거나 우회하지 않았다. C: 여유 공간은 확인 당시43,004,162,048B였다. 검증용 작은 로그와 파일 metadata JSON은 로컬에 보존하고 공개 소스에는 넣지 않았다.

공식 통합 Excel E001~E090 값/수식을 보존하고 E091~E099를 추가했다(총99건·다음E100). 정상본 백업·후보 재열기/렌더·공식 교체 후 재열기로 확인했다. 원본 Excel과 실제 사용자 진단 로그는 로컬 개발 관리 자료이며 설치 패키지나 공개 소스에 포함하지 않는다. 로컬 실사용 설치본/설정은 이 업그레이드 검사에 사용하지 않았다. 개발용/포터블 실행본은 기존과 같이 자동 업데이트 대상이 아니다.

남은 제한: 실제 iPhone 장기 반복 재연결·다양한 코덱·125%/150% 외 모든 배율/PC는 추가 확인 대상이다. 검색 symbolic-link 검사는 로컬 OS 권한으로 미실행했다. 기존 unsigned 정책을 유지한다. iPhone 원본 삭제/쓰기·직접 사진 앱 저장은 지원하지 않는다.

공식 파일 교체/재열기 후 이번 작업의 후보 XLSX·검사용 임시 렌더 등8개(1562294 B)를 명시적 경로로 정리했다. 공식 정상본 백업과 최소 재사용 이력 스크립트/검증 사실은 보존했다.
