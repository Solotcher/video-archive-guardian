# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1/next4 (4차 지시서 v4.0 — N4-00~02·04(멀티트랙+100만 실측)·07·08(수정·재검증 PASS)·09(smoke)·10 완료, N4-03 부분·중간 삽입 BLOCKED, N4-05/06 잔여)
active_task: feature/vag-lsh-disk — B안 디스크 집계와 Stage 8 분할 조회 구현, §7 규모별 합성 검증 및 §8 압축 실험. 저장 예산 초과로 제품 기본 A 유지. 웹 검토용 브랜치.
review_validation: 2026-12-26 Category!=Load 424/425, 실패 0, 기존 건너뜀 1. 100만 전수 재실행 및 B안 제품 전환은 보류.
disk_validation: 2026-12-22 Category!=Load 423/424, 실패 0, N403 기존 Skip 1. Release 선별 9/9, CLI·Desktop 빌드 통과. 작업 트리에는 기존 fpcalc·Debug Rga006Worker 선행 준비 필요.
state: 사용자 결정(2026-12-21) B안 (16,4)+cap 65536 채택. 현 제품 A안 b16d33e(K100, 회귀 413/414) 유지. 2026-12-22 B안 100만 무제한 자원 실측 1/1 통과(쿼리 26시간 10분 50초, §3-4, recall 미측정·A안 직접 비교 불가). 1만 합성 K 비교 완료(§5). 99.596%는 실제 영상 탐지율이 아님.
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: b16d33e((a)분 본 커밋 완료 — 9069e9d 바로 다음;FingerprintCandidateSearcher top-K 100·N404LshTopKTests·실험 파일 top-K 스윕·STATUS — 로컬 전용·푸시 없음) — B분 미커밋(N404LshRedesignTests 100만 자원 검증 1건)
changed_files(ADR (a)분, 커밋 완료): src/Archive.Application/FingerprintCandidateSearcher.cs(candidateTopK 파라미터·기본 100 — recall 지배 한계 해소), tests/Unit/N404LshTopKTests.cs(신규 — 제품 반영 검증 2건), tests/Unit/N404LshRedesignTests.cs(top-K 스윕만 인덱스 반영 — 100만 검증 제외), docs/STATUS.md · changed_files(B분, 미커밋 — 작업 트리 유지): tests/Unit/N404LshRedesignTests.cs(100만 (16,4)+cap 65536 자원 검증 1건)
last_completed_task: RGA-002 — 근본 원인 FILE_RENAME_INFO.FileName NUL 종결 누락(MSDN FileName="NUL-terminated" 근거·최소 재현으로 제품 코드 문제 확정 — OS 문제 아님, 백신 가설 폐기). 수정(NUL 종결 2바이트 추가·bool MarshalAs 명시) 후 20회·100회(한글·영문·특수문자·180자·.MKV)·1,000회 실측 결함 0건 — 이름 정확·신원 보존·SHA-256 불변·원본 부재/목적지 존재. 이전: 로컬 커밋 3건 승인(3602c8a N4-07·56eac10 N4-04·50d2428 N4-08)
changed_files(RGA-002 수정분)는 커밋 cad9d30에 포함됨. contracts_or_ADR_changes: DB 스키마 v2 유지. 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test (Category!=Load) → **411 통과/0 실패/1 skip/412, exit 0 — N406 5건 추가**
  - dotnet test N406WorkerCrashTests 단독 → **5/5, exit 0(2회 연속)**
  - worker exit=1 원인 실측: stderr가 .NET 런타임 시작 오류("지원하지 않는 형식이거나 파일을 찾을 수 없어...") — 테스트 WorkerDll 경로 계산(".. "4개→tests/tools/ 부재, 5단계 필요) 결함 확정. 잔존 scratch + sqlite3로 operations·paths 조회 — 도달 회차 잔존 6건(RENAMED×2·COMMITTED×4)으로 worker는 실제 5경계 도달 중이었음. 하네스 3결함(--root 중첩 dir/src/src·격이 대상 사전순 역전·dest "dup" 매칭+COMMITTED 판정 부재 기대) 정정 — 제품 코드·worker 무변경
  - git commit/push → 로컬 2건 미푸시(8d5c576·d74aae2), RGA-006분 미커밋 — **커밋·푸시 승인 대기**
  - dotnet test tests/Unit --filter 'FullyQualifiedName~N404LshTopKTests|FullyQualifiedName~N404LshRedesignTests.top_K_' → 3/3, exit 0((a) 커밋 전 검증 — TopK 2건·top-K 스윕 1건)
  - git add 선택 스테이징(RedesignTests는 top-K 스윕 hunk만 인덱스 — B 100만 테스트는 작업 트리 유지) → git commit 로컬((a)분 — 푸시 없음) → 로컬 미푸시 5건
  - 100만 (16,4)+cap 65536 자원 검증 Load 테스트(2026-12-21 18:33 시작 → 2026-12-22 20:44 종료·총 1.0909일) → 1/1 통과 — %TEMP%\lsh-164-1m.log 최종 출력으로 검증(재실행 없음)
tests_passed / failed / not_run: 전체 413/414(0 실패·1 skip)·N404LshTopK 2/2(제품 반영 검증)·N406 5/5·N404LshRedesign 실험 4/4(스윕·10만 확장·멀티프로브·top-K 스윕 — Load 분리·B분 미커밋) + 100만 자원 검증 1/1(2026-12-22 완료)·RGA002 7/7·N407 8/8·검색 회귀 15/15·RGA-007(타 볼륨 경로 대기) BLOCKED
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉), ffmpeg 9.0.1 gyan full(libvmaf v0.6.1 — 결함 실측·대조 실험 예정) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13 읽기 전용 dry-run), INV-01~07 유지, 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007), 실제 방송 원본 미접근(합성 코퍼스·scratch만), rename 실패 시 원본 잔존·재시도/백신 비활성화/조건 완화 미사용
known_risks_or_blockers: libvmaf v0.6.1 모델 한계(블러·업스케일 쌍 100 포화 — **빌드 무관 확정**: BtbN 비교 소수점 일치) → VmafIsDefect fail closed 유지, **빌드 교체로 해결 불가 — 상류(libvmaf) 대응 여부 별도**, VMAF 절대 임계 금지 확정(진짜 1440p도 40.86), VFR fps 정규화 시간축 어긋남, **지문 LSH — 재설계 실험 실측 확정(2026-12-21, 커밋 9069e9d): recall 20.8%의 실체는 top-K=20 잘림(모든 구성 수렴) — 잘림 없으면 (8,8) 42.8%·(16,4) 99.6%(쿼리 9~11배·후보쌍 2.3배·10만 행부터 posting cap 4096 포화 — 채택 시 cap 조정 필수)·멀티프로브 불리(26.3%·0.3s) — 사용자 최종 결정 B안((16,4)+cap 65536) 채택 확정("그냥 B안으로 가자" — 직전 A 유지 대체, 100만 자원 검증 완료(2026-12-22·§3-4 — 쿼리 26시간 10분 50초·Overflow 0.0%·RAM 구축후 915/종료 1,749MB·recall 미측정) 후 실제 제품 K=100 vs 무제한 recall·후보량 비교 후 제품 전환), 누락 쌍 Unknown 유지가 안전장치**, 지문 검색 비선형(100만 145.6s — ADR 후속; 다른 분포·캐시·DB·당시 K20 조건이라 K100 A와 직접 비교 불가), 증분 갱신 최적화 부재(전체 재구축 1.5s/1만+5천 지문 — 후속 과제), 1000만 지문은 중간 규모·자원 예산 검증 후, **푸시 승인 대기(로컬 5건 — (a)분 커밋 포함)**, RGA-007 타 볼륨 경로 사용자 지정 대기, N4-03 중간 삽입 BLOCKED(Stage 8/9 설계 변경 사용자 결정 대기 — CP-060), PDQ 채택 보류, fpcalc 멀티트랙 첫 트랙만, 오디오 오프셋 64청크 상한(CP-056), Stage 4 스케줄러 순차(N4-09 후속), 장시간 Soak은 실행 승인 대기
resume_from_exact_step: §8 압축 실험 9,480,010쌍 복원 일치. 신규 후보 파일 19,794,140B, 제품 DB 미변경. 임시 집계+압축 가정도 전수 예산 168.32GiB > 여유 107.01GiB. 전수 BLOCKED. 분할 집계·상태 변경분 분리와 32비트 저장 제한 해결 후 재평가.
next_task: 후보 저장 정책 재설계 → 안전 예산 확인 → 전수·제품 전환·영상 검증(커밋·푸시 별도 승인) → N4-03 결정(옵션 (a)) → N4-05/06 → N4-09 Soak(승인) → N4-10 통합

## Phase 0 진행 현황

| 작업 | 내용 | 상태 |
|---|---|---|
| TASK-000 | 저장소 초기화·문서 구조·PRD 등록·위험 register·의존성 후보표 | 완료 (커밋 64bbe9e) |
| TASK-001 | PRD 분석: 요구사항·불변조건·Phase 0 검증 항목 매핑 | 완료 |
| TASK-002 | 오픈소스 검증: VDF/Czkawka/Similario/PDQ/Chromaprint 릴리스·라이선스·재사용 | 완료 |
| TASK-003 | FFmpeg CPU vs RX 7600 D3D11VA 디코딩 경로 검증 | 완료 (합성 데이터 실측) |
| TASK-004 | 지문·부분 중복·대용량 인덱싱 타당성 검토 | 완료 |
| TASK-005 | ADR 작성 (재사용·언어/GUI·지문·인덱스·배포·라이선스) | 완료 (제안 상태, 승인 대기) |
| TASK-006 | Phase 0 종합 보고서 + 사용자 승인 요청 | 완료 — **승인 대기** |

## 안전 제약 (모든 작업에 적용)

- 실제 방송 원본 영상의 수정·이동·삭제 금지. 모든 검증은 합성 데이터 또는 별도 사본으로만 수행.
- Phase 0에서는 프로그램 구현 금지. 기술 검증용 최소 PoC만 별도 구분.
- 서브에이전트 동시 실행 최대 1개. HTTP 429 시 제한된 지수 백오프, 실패 작업을 완료 처리하지 않음.
- Phase 0 보고 및 사용자 승인 전까지 다음 단계 진행 금지.
