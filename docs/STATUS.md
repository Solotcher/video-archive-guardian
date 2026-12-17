# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1/next4 (4차 지시서 v4.0 — N4-00 기준선·N4-01 스캔 비선형 해소 완료, N4-02 진행 예정)
active_task: N4-02 Stage 4 분석 분류·예약 연결 착수 전
state: N4-00·N4-01 완료(커밋 대기 — next4 §1.7 자동 커밋 금지), N4-02~03 우선 순차
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-058 (N4-01 완료, 미커밋 — 기준 HEAD cfa0635)
last_completed_task: N4-01 — 스캔 비선형 원인 3건 실측(EXPLAIN: files 커버링 인덱스 전체 스캔·paths 스캔·fsync) → 개선(volume_id 조건 SEARCH 전환·idx_paths_file 가산·단일 원자 트랜잭션) → 전후: 1만 75.6s→8.9s(8.5배), 5만 1508.4s→216.2s(7.0배, 목표 5분 달성), 스케일 24.3배는 미달(디스크 I/O 바운드 — N4-02 병렬화 후속). 상세: docs/checkpoints/CP-058-n401-scan-perf.md
changed_files(N4-00~01, 미커밋): CoverageVerifier.cs, Scanner.cs, DatabaseSchema.cs, tests/Unit/Audit004TrackEvidenceTests.cs(신규)·N401ScanDiagTests.cs(신규), README.md, docs/gate/GATE-B-SUBMISSION.md, docs/next4.md(신규), docs/audit/AUDIT-004.md(신규), docs/checkpoints/CP-057·058(신규), docs/STATUS.md
contracts_or_ADR_changes: DB 스키마 — idx_paths_file 가산 인덱스(가산 마이그레이션, IF NOT EXISTS·DROP INDEX 롤백 가능 — next4 §2 허용). 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test → 성공(380/380 Category!=Load — N4-00, 374+6=380 재확인 N4-01, 12m55s·11m34s + RGA002 단독 4/4)
  - 부하(Category=Load) → 개선 후 1만 스캔 8.9s·5만 216.2s(2/2 통과)
  - git commit/push → **미수행(next4 §1.7 자동 커밋 금지 — 사용자 승인 대기)**
tests_passed / failed / not_run: 380(+4) / 0 / 0 (dotnet test 실측; 부하 별도 2/2 — 소규모 합성 범위)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13도 읽기 전용 dry-run), INV-01~07 유지(트랙 충돌 자동 처리 금지 INV-02, 내용 미검증 HOLD, GA-006 길이 근거), 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007)
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 간섭 — 전체 부하 시 재현·단독 통과), fpcalc 멀티트랙은 첫 트랙만(실측), Stage 4 미연결로 지문이 전체 대상 실행, Stage 9 프레임 매칭 O(N·M)(10만+ 보강 필요), 저해상도(160×90) 합성 VMAF 절대값은 모델 스케일 밖(실측 52~55 — 실물 해상도 캘리브레이션 필요), 품질 측정 구간 10s 상한(샘플링), Stage 9~11 threshold 24·dense probe 상수·Stage 13 완전 커버 상수(0.95+잔여 1.5s)·코퍼스 gradients 상수는 합성 실측 기준 실험 기본값, testsrc2 자기유사성 역방향 오탈 커버(실측 — Stage 13 REVIEW로 방어), 오디오 오프셋 검색 범위 64청크(~2분) 상한(CP-056), 스캔 비선형 잔여(파일당 고정 디스크 I/O — 1만→5만 24.3배, N4-02 병렬화 후속), 장시간 soak·다중 HDD·DB 장애 실측 미실측(next4 §10), TrackVerifier 증거 승격 결함 해소(AUDIT-004-D1)
resume_from_exact_step: N4-02 착수 — Stage 3+2 결합으로 Stage 5/6 대상 구성, 완전 동일 그룹 대표 지문 공유, JobStore 멱등 키(버전·모달리티·알고리즘·파라미터), ResourceManager 실제 worker 연결(HDD당 읽기 1), 진행률(예약/완료/재사용/실패/취소). 상세 next4 §3 N4-02·CP-058
next_task: N4-02 → N4-03(UniqueObserved) → N4-04~10 (next4 §4 순서)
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
