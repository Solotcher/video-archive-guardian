# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1 개발 (next3.md — P1-013 통합 분석 파이프라인 전체(Stage 1~14) 완료)
active_task: P1-015(실제 품질 평가) 착수 전
state: 진행 (P1-013 완료, P1-015 → P1-014 GUI → P1-016 통합·부하 → GATE B 잔여)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-050 (P1-013 Stage 12~14 완료, HEAD 54973e3)
last_completed_task: P1-013 Stage 12 트랙·품질 비교(TrackQualityComparer — AUD-007·GA-007 근거 격상, 대리 품질 기록, cdac51f) / Stage 13 보존 권장·검토 상태(PartialDuplicatePlanner — REVIEW/HOLD/격리 후보, 298e712) / Stage 14 보고서 확장(Coverage 요약·CLI, 54973e3) / Stage 11 정정(dense 최장 런·파일 끝 예외 완화). 상세·판정: docs/checkpoints/CP-050-p1013-stage12-14.md
changed_files(세션): 신규 4개(TrackQualityComparer·PartialDuplicatePlanner·P1013TrackQualityTests·P1013PartialPlannerTests), BoundaryPrecisionAnalyzer.cs(예외 완화·최장 런), MediaWorker.cs(seek dense 추출), MediaMetadataStore.cs(StartUs), AnalysisPipeline.cs(Stage 12~14 연결·TrackConflicts·Coverage), Program.cs(CLI 3행)
contracts_or_ADR_changes: DB 스키마 v2 유지(quality 테이블 stage12-v1 기록 시작 — values_json{tracks,quality,metrics,duration_us}, VERIFIED·CANDIDATE 병존). 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test → 성공(343/343 RGA002 제외, 2회 + RGA002 단독 4/4 — 간헐 2회 재현·보고)
  - git commit/push → 성공(cdac51f·298e712·54973e3, main = origin/main)
tests_passed / failed / not_run: 343(+4) / 0 / 0 (dotnet test 실측 — RGA002 간헐 2회 재현, 단독 통과)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13도 읽기 전용 dry-run), INV-01~07 유지(트랙 충돌 자동 처리 금지 INV-02, 내용 미검증 HOLD, GA-006 길이 근거), 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007)
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 간섭 — 본 세션 전체 부하 시 2회 재현·빈도 상승 추정), fpcalc 멀티트랙은 첫 트랙만(실측), Stage 4 미연결로 지문이 전체 대상 실행, Stage 9 프레임 매칭 O(N·M)(10만+ 보강 필요), Stage 9~11 threshold 24·dense probe 상수(±2s·10fps·비율 0.8·최장 런 갭 150ms)·Stage 13 완전 커버 상수(0.95+잔여 1.5s)는 합성 실측 기준 실험 기본값, testsrc2 자기유사성 역방향 오탈 커버(실측 — 실물 반복 콘텐츠 동일 위험, Stage 13 REVIEW로 방어)
resume_from_exact_step: P1-015(실제 품질 평가, AUD-015) 착수 — FFmpeg 실측 지표로 Stage 12 대리 품질 교체, UnknownDimensions 감소. 상세 CP-050. 이후 P1-014 GUI → P1-016 통합·부하 → GATE B
next_task: P1-015 → P1-014 → P1-016 → GATE B (next3 §12 순서)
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
