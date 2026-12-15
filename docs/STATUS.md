# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: 0
active_task: AUD-004 (next.md — 동일/교차 볼륨 분리)
state: IN_PROGRESS (감사 보완 STEP 01 — AUD-003 완료)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: (CP-025 — AUD-003 커밋)
last_completed_task: AUD-003 — DB 단일 진실 원천 전환(SafeExecutor·CrossVolumeCopier가 planId+versionId만 수용), PlanGate 공용 게이트(승인 상태·격리 대상·exact 전용·digest 재계산 대조·중복 방지·protected 재검증), 승인 DB 기록 — TDD(RED 9/9→GREEN), 테스트 159개 전부 통과
changed_files: src/Archive.Application/SafeExecutor.cs, src/Archive.Application/CrossVolumeCopier.cs, src/Archive.Application/PlanGate.cs, src/Archive.Application/RetentionPlanner.cs, src/Archive.Desktop/ViewModels/ViewModels.cs, tests/Unit/SafeExecutorTests.cs, tests/Unit/CrossVolumeTests.cs, tests/Unit/QuarantineViewModelTests.cs, tests/Unit/Aud001KeeperTests.cs, docs/audit/AUDIT-001.md, docs/checkpoints/CP-025-aud003.md, docs/STATUS.md
contracts_or_ADR_changes: 없음 (ADR 미작성 단계)
commands_run_and_exit_codes:
  - git init -b main → 성공
  - git config user.name/email (저장소 로컬) → 성공
  - PRD 원본 → docs/PRD.md 복사 → 성공
tests_passed / failed / not_run: not_run (해당 없음 — 문서 작업)
fixture_and_dependency_versions: 미고정 (TASK-002/003에서 확정 예정)
safety_invariants_verified: INV-01~07 PRD로부터 파악 완료 (TASK-001에서 분석 문서화)
known_risks_or_blockers: dotnet SDK 10.0.405 설치 완료(T010 blocker 해소), fpcalc 미설치(Phase 1 확보 필요). 기타: docs/research/risk-register.md (R-01~R-13)
resume_from_exact_step: AUD-004 착수 — 동일/교차 볼륨 분리(볼륨 ID 기반 판단, junction·mount 우회 방어, 격리 디렉터리 스캔 제외, 여유 공간 확인 — TDD 재현 테스트 선행)
next_task: AUD-004 → AUD-005 (파일 버전·캐시 무결성)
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
