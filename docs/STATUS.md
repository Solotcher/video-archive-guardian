# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1/next4 (4차 지시서 v4.0 — N4-00~02·04(멀티트랙+100만 실측)·07·08(관측)·09(smoke)·10 완료, N4-03 부분·중간 삽입 BLOCKED, N4-05/06 잔여)
active_task: 사용자 승인 대기(커밋) → 승인 후 N4-08 후속(rename 원인 특정)·N4-03 결정
state: N4-07 완료(다구간·libvmaf 결함 방어), N4-04 잔여 완료(100만 지문 145.6s·recall 검출), N4-08 RGA-002 결함 확정(이름 손상) — CP-063
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-063 (N4-07·04·08, 미커밋 — 커밋 기준 HEAD 9cbf06a)
last_completed_task: N4-08 — RGA-002 백오프 제거 20회 실측: "간헐 실패"의 정체 = rename 후 실제 파일명 손상(쓰레기 바이트) — 예상 이름 존재·ID 조회 실패, rename 자체 실패(Win32Error=123) 2~3/20 — 실패 시 원본 잔존(안전 계약 유지). 백신 간섭 가설 대체(기존 PoC 백오프가 결함 은폐). 버퍼 구성 진단 통과 — 원인은 실행 경로 다른 요소, 특정 전 핸들 rename 운영 금지·우회 금지 유지
changed_files(N4-07/04/08, 미커밋): QualityMeasurer.cs, CandidateIndex.cs, FingerprintCandidateSearcher.cs, NativeFileId.cs(진단 조회 — 동작 불변), tests/Unit/N407QualityWindowsTests.cs(신규), N404FingerprintScaleTests.cs(신규 Load), N408Rga002RepeatTests.cs(신규), N408RenameBufferTests.cs(신규 진단), benchmarks/create_quality_corpus.ps1(신규), benchmarks/results/quality-corpus-N407.csv(신규), docs/research/N407-quality-measurement.md·N404-fingerprint-scale.md·N408-rga002-observations.md(신규), docs/checkpoints/CP-062·CP-063(신규), docs/STATUS.md
contracts_or_ADR_changes: DB 스키마 v2 유지(quality values_json params.windows 가산, candidate_edges 행 구조 불변 — 트랜잭션 묶음만). 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test (Category!=Load) → **403 통과/1 실패(N408 실측 — 결함 재현 기록)/1 skip/405**, exit 1(실측 FAIL)
  - dotnet test N407 → RED 3/3 → GREEN 8/8; N404 Load 추이 4케이스 통과(100만 145.6s); N408 단독 → 1 실패(실측 기록)
  - dotnet test RGA002 단독 → 4/5(백오프 PoC 통과·N408 실측 FAIL), exit 1
  - pwsh benchmarks/create_quality_corpus.ps1 → 13종 생성+12쌍 CSV, exit 0
  - git commit/push → **미커밋 — 사용자 승인 대기**
tests_passed / failed / not_run: N407 8/8·P1015/P1013 60/60·검색 회귀 15/15·N404 Load 4케이스 / N408 실측 FAIL(간헐 결함 재현 — 기록 목적) / 1000만 지문·RGA-006·RGA-007 BLOCKED
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉), ffmpeg 9.0.1 gyan full(libvmaf v0.6.1 — 결함 실측) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13 읽기 전용 dry-run), INV-01~07 유지, 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007), 실제 방송 원본 미접근(합성 코퍼스·scratch만), rename 실패 시 원본 잔존 확인
known_risks_or_blockers: **RGA-002 rename PoC 이름 손상 결함(실측 확정 — 쓰레기 바이트, 10~13/20) — 원인 특정 전 운영 금지·경로 기반 우회 금지**, **libvmaf(ffmpeg 9.0.1) 스코어링 결함(블러·업스케일 쌍 100 포화) → VmafIsDefect fail closed, 근본 해결은 ffmpeg 빌드 교체(승인 필요)**, VMAF 절대 임계 금지 확정(진짜 1440p도 40.86), VFR fps 정규화 시간축 어긋남, 지문 검색 비선형(100만 145.6s — width·bands 재설계는 ADR 후속 승인), 1000만 지문 BLOCKED(자원 상한), RGA-006/007 BLOCKED(전용 scratch·타 볼륨 2곳 미제공), N4-03 중간 삽입 BLOCKED(Stage 8/9 설계 변경 사용자 결정 대기 — CP-060), PDQ 채택 보류, fpcalc 멀티트랙 첫 트랙만, 오디오 오프셋 64청크 상한(CP-056), Stage 4 스케줄러 순차(N4-09 후속), 장시간 soak·다중 HDD·DB 장애 미실측(next4 §10)
resume_from_exact_step: 사용자 승인(커밋) → N4-08 후속(rename 원인 특정 — 버퍼 덤프·실행 경로 디버그) → N4-03 결정(옵션 (a)) → N4-05/06(외부 패키지 승인) → N4-09 장시간(승인) → N4-10 통합(GATE-B 재갱신)
next_task: 사용자 승인 대기 — 커밋 승인 시 N4-07/04/08분 커밋·푸시 후 재개
```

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
