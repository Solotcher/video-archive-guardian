# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1 개발 (next3.md - 3차 감사·P1 계획서 v3.0, §13 세션 범위 완료)
active_task: 없음 - next3.md §13 범위 완료, 독립 검수 요청 대기
state: HOLD (P1-013 통합 파이프라인 진입 전 사용자 검토 필수)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-044 (P1-011 보완 완료 — 드리프트·불연속 PTS 분류)
last_completed_task: P1-011 보완 — ClassifyMotion(드리프트 선형 오프셋 분류·piecewise 편집·상수), 불연속 PTS 세그먼트 경계 처리. 이전: RGA-007 검증 복사 경로 실측(volumeResolver 주입, .partial→해시검증→rename→원본삭제) + P1-010 물리 디스크 매핑(IOCTL)·동시성 게이트·증분 스캔 1000파일 실측 + P1-011 10만 히트 469ms + P1-012 10만 지문 add 584ms·p95 429µs + PDQ 검토 보고(보류). 테스트 294개 전부 통과 지문 인덱스 posting 상한 실제 적용(도달 후 추가 중단), RemoveVersion(파일 단위 삭제), HitCount·TopKTruncated 명시, AlgorithmVersion·파라미터 노출 - 테스트 275개 전부 통과(2회 연속)
changed_files(세션): FileMutationGate.cs(신규), SafeExecutor/CrossVolumeCopier/Recovery(P1-000 게이트), NativeFileId(GetIdFromHandle·RenameByHandle), ExactHasher(GetFsFileIdFromHandle), Scanner(P1-010 재작성), TemporalAligner(P1-011), CandidateIndex(P1-012), Database.cs, tests 8개 신규
contracts_or_ADR_changes: DB 스키마 v2 유지 + operations.related_op_id. 신규 의존성 없음. InternalsVisibleTo(Unit) 추가
commands_run_and_exit_codes:
  - dotnet test → 성공(275/275, 건너뜀 0)
  - git commit/push → 성공(main = origin/main)
tests_passed / failed / not_run: 299 / 0 / 0 (dotnet test 실측, 병렬화 비활성화)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금(3 진입점 차단·원본 무변화 실측), INV-01~07 유지
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 실시간 검사 간섭 — 백오프 재시도 완화, 재현 시 Win32Error 확인), P1-013 잔여 Stage 4~12·GUI 연결은 후속 세션 - 상세: docs/audit/AUDIT-003.md
resume_from_exact_step: 독립 검수 응답 대기 - 승인 시 P1-013(통합 분석 파이프라인) 착수
next_task: P1-013 (사용자 검토 승인 후) - P1-014~016, GATE B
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
