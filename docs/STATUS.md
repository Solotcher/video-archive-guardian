# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: 0
active_task: T041 (PRD — visual/audio fingerprint providers)
state: IN_PROGRESS (Phase 1 — T040 완료)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: (CP-015 — T040 MediaWorker 커밋)
last_completed_task: T040 — MediaWorker(격리 프로세스, bounded pipe, timeout, cancellation, ArgumentList injection 방지, ProbeFfmpeg·ExtractPcm·ExtractGrayFrames), ResourceManager(전역+디스크 그룹 상한, Drain/Resume), 테스트 79개 전부 통과(실패 0)
changed_files: src/Archive.Application/MediaWorker.cs, src/Archive.Application/ResourceManager.cs, tests/Unit/MediaWorkerTests.cs, tests/Unit/ResourceManagerTests.cs, docs/tasks/T040-MediaWorker.md, docs/STATUS.md
contracts_or_ADR_changes: 없음 (ADR 미작성 단계)
commands_run_and_exit_codes:
  - git init -b main → 성공
  - git config user.name/email (저장소 로컬) → 성공
  - PRD 원본 → docs/PRD.md 복사 → 성공
tests_passed / failed / not_run: not_run (해당 없음 — 문서 작업)
fixture_and_dependency_versions: 미고정 (TASK-002/003에서 확정 예정)
safety_invariants_verified: INV-01~07 PRD로부터 파악 완료 (TASK-001에서 분석 문서화)
known_risks_or_blockers: dotnet SDK 10.0.405 설치 완료(T010 blocker 해소), fpcalc 미설치(Phase 1 확보 필요). 기타: docs/research/risk-register.md (R-01~R-13)
resume_from_exact_step: T041 착수 — **fpcalc v1.6.2 확보 선행**(LGPL 빌드 다운로드→SHA-256→DEPENDENCIES.md) → VisualFingerprint(PDQ 어댑터 or pHash)·AudioFingerprint(Chromaprint raw)
next_task: T041 → T042 (candidate indexes — recall vs brute baseline)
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
