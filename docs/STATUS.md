# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1 개발 (next3.md — P1-013 전체 + P1-015 실측 품질 + P1-014 v1 UI 연결 완료)
active_task: P1-014 잔여(사용자 상호작용 검증·나머지 화면) / P1-016 착수 전
state: 진행 (P1-013·P1-015·P1-014 v1 완료, P1-014 잔여 → P1-016 → GATE B 잔여)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-052 (P1-014 v1 완료, HEAD e6621e5)
last_completed_task: P1-014 v1 실제 분석 UI 연결(AnalysisViewModel — 파이프라인 UI 스레드 밖 실행·한글 요약 9지표·보존 권장 목록·진행률/ETA 미산출 상시 표시·오류 전파 금지, MainWindow 실제 분석 화면, 격리 명령 없음 잠금 유지, 앱 시작 실측, e6621e5). 상세·판정: docs/checkpoints/CP-052-p1014-gui-v1.md
changed_files(세션): 신규 2개(AnalysisViewModel+AnalysisSummaryRow·P1014AnalysisUiTests 7건), MainWindow.axaml·axaml.cs(실제 분석 화면)
contracts_or_ADR_changes: DB 스키마 v2 유지. 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test → 성공(355/355 RGA002 제외 + RGA002 단독 4/4)
  - dotnet run(Archive.Desktop) → 프로세스 시작·유지 실측 성공
  - git commit/push → 성공(e6621e5, main = origin/main)
tests_passed / failed / not_run: 355(+4) / 0 / 0 (dotnet test 실측)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13도 읽기 전용 dry-run), INV-01~07 유지(트랙 충돌 자동 처리 금지 INV-02, 내용 미검증 HOLD, GA-006 길이 근거), 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007)
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 간섭 — 전체 부하 시 재현·단독 통과), fpcalc 멀티트랙은 첫 트랙만(실측), Stage 4 미연결로 지문이 전체 대상 실행, Stage 9 프레임 매칭 O(N·M)(10만+ 보강 필요), 저해상도(160×90) 합성 VMAF 절대값은 모델 스케일 밖(실측 52~55 — 실물 해상도 캘리브레이션 필요 P1-016), 품질 측정 구간 10s 상한(샘플링 — 전 구간은 P1-016), Stage 9~11 threshold 24·dense probe 상수·Stage 13 완전 커버 상수(0.95+잔여 1.5s)는 합성 실측 기준 실험 기본값, testsrc2 자기유사성 역방향 오탈 커버(실측 — Stage 13 REVIEW로 방어)
resume_from_exact_step: P1-014 잔여(사용자 수동 상호작용 검증 — 타임라인 비교·비교 재생 화면) 또는 P1-016(통합·부하 테스트 — 합성 코퍼스 manifest 기반 precision/recall, 1만/5만 파일) 착수. 상세 CP-052. 이후 GATE B
next_task: P1-014 잔여 / P1-016 → GATE B (next3 §12 순서)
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
