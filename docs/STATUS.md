# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: 0
active_task: GATE A (next.md — P0 전체 회귀 테스트 및 독립 검수)
state: IN_PROGRESS (감사 보완 STEP 03 — AUD-009 완료, GATE A 진입)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: (CP-031 — AUD-009 커밋)
last_completed_task: AUD-009 — Recovery.Restore에 사전 저널(RESTORE_PREPARED) 기록, 복구 전 해시 검증, 이동 후 원본 저널 phase RESTORED 갱신, 멱등 재개(RESTORED 재호출 시 현재 위치 검증 반환), fail closed — TDD(RED 3/4 재현→GREEN), 테스트 195개 전부 통과
changed_files: src/Archive.Application/Recovery.cs, tests/Unit/Aud009RecoveryTests.cs, docs/audit/AUDIT-001.md, docs/STATUS.md
contracts_or_ADR_changes: 없음 (ADR 미작성 단계)
commands_run_and_exit_codes:
  - git init -b main → 성공
  - git config user.name/email (저장소 로컬) → 성공
  - PRD 원본 → docs/PRD.md 복사 → 성공
tests_passed / failed / not_run: not_run (해당 없음 — 문서 작업)
fixture_and_dependency_versions: 미고정 (TASK-002/003에서 확정 예정)
safety_invariants_verified: INV-01~07 PRD로부터 파악 완료 (TASK-001에서 분석 문서화)
known_risks_or_blockers: dotnet SDK 10.0.405 설치 완료(T010 blocker 해소), fpcalc 미설치(Phase 1 확보 필요). 기타: docs/research/risk-register.md (R-01~R-13)
resume_from_exact_step: GATE A — P0 전체 회귀 테스트 완료(195/195) 후 독립 검수 요청 및 사용자 보고
next_task: GATE A 통과 시 STEP 04(P1 AUD-010~012) — **사용자 검토 후 진입** — AUD-007 완료(CP-029)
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
