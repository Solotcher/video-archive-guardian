# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1/next4 (4차 지시서 v4.0 — N4-00~02 완료, N4-03 부분 완료·중간 삽입 BLOCKED)
active_task: N4-03 중간 삽입 관측을 위한 Stage 8/9 설계 변경 사용자 결정 대기
state: N4-00~02 완료, N4-03 부분 완료(앞 추가·동일 복제본 실측 완료, 중간 삽입 BLOCKED — CP-061)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-061 (N4-03 부분 완료, 미커밋 — 커밋 기준 HEAD 03c584d)
last_completed_task: N4-03 진행 — DiscrepancyVerifier 구현 완료(1초 창 dense 관측·방향별 소유 기록·Unknown 유지 fail closed·근거 quality 기록), 앞 추가·동일 복제본 테스트 통과, 중간 삽입(concat 영상) 시나리오 디버깅 필요 — 재개 위치 CP-060. docs/audit/AUDIT-004.md·GATE-B-SUBMISSION 갱신(N4-00분)
changed_files(N4-03, 미커밋): DiscrepancyVerifier.cs(신규), AnalysisPipeline.cs(N4-03 연결), tests/Unit/N403DiscrepancyTests.cs(4건 중 2통과·2미완), docs/checkpoints/CP-060(신규)
contracts_or_ADR_changes: DB 스키마 v2 유지(coverage status=UNIQUE_OBSERVED 추가 사용, quality metric_version=n403-v1). 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test → N403DiscrepancyTests 2/4(나머지 진행 중), 이전 전체 388/388 + RGA002 4/4
  - git commit/push → **03c584d 푸시 완료, N4-02분(N4-03 포함) 미커밋 — 사용자 승인 대기**
tests_passed / failed / not_run: N403 2/4(진행 중) / 전체 이전 기준 388(+4) / 0 — N4-03 완료 후 전체 회귀 재실행 필요
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13도 읽기 전용 dry-run), INV-01~07 유지(트랙 충돌 자동 처리 금지 INV-02, 내용 미검증 HOLD, GA-006 길이 근거), 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007)
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 간섭 — 전체 부하 시 재현·단독 통과), fpcalc 멀티트랙은 첫 트랙만(실측), Stage 4 미연결로 지문이 전체 대상 실행, Stage 9 프레임 매칭 O(N·M)(10만+ 보강 필요), 저해상도(160×90) 합성 VMAF 절대값은 모델 스케일 밖(실측 52~55 — 실물 해상도 캘리브레이션 필요), 품질 측정 구간 10s 상한(샘플링), Stage 9~11 threshold 24·dense probe 상수·Stage 13 완전 커버 상수(0.95+잔여 1.5s)·코퍼스 gradients 상수는 합성 실측 기준 실험 기본값, testsrc2 자기유사성 역방향 오탈 커버(실측 — Stage 13 REVIEW로 방어), 오디오 오프셋 검색 범위 64청크(~2분) 상한(CP-056), 스캔 잔여 비선형(파일당 고정 디스크 I/O — N4-02 병렬화 후속), Stage 4 스케줄러 순차 실행(per-disk 매핑 후속 N4-09), 장시간 soak·다중 HDD·DB 장애 실측 미실측(next4 §10), TrackVerifier 증거 승격 결함 해소(AUDIT-004-D1), Stage 4 미연결 한계 해소(N4-02)
resume_from_exact_step: N4-03 재개 — 옵션 (a) Stage 9 확장(SpanAligner가 CROSS_INCONCLUSIVE 오디오 Uncertain 쌍도 비주얼 정렬·audio-unknown 표기) 구현 전 사용자 확인 → DiscrepancyVerifier 중간 삽입 관측 재검증 → Timeline UNIQUE 표기 → 회귀. 상세 CP-060
next_task: N4-03 완료 → N4-04~10 (next4 §4 순서)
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
