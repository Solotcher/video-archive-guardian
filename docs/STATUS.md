# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1 개발 (next3.md — P1-013 통합 분석 파이프라인 Stage 7~11 완료)
active_task: P1-013 Stage 12(트랙·품질 비교) 착수 전
state: 진행 (Stage 2·5·6·7·8·9·10·11 완료, Stage 12·13/14 확장·GUI 잔여)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-049 (P1-013 Stage 11 완료, HEAD 1f94738)
last_completed_task: P1-013 Stage 11 — 후보 경계 정밀 분석: 병합 CANDIDATE를 정렬 세그먼트 교집합 단위로 분해, 경계 인접+내부 probe 10fps dense 재추출 재검증, 승격 최소 조건 5항 판정(BoundaryDecider), 통과분만 VERIFIED 추가·원 CANDIDATE 유지 fail closed(1f94738). 상세·판정: docs/checkpoints/CP-049-p1013-stage11.md
changed_files(세션): 신규 2개(BoundaryPrecisionAnalyzer·P1013BoundaryTests 14건), MediaWorker.cs(seek dense 추출·stderr 반환), MediaMetadataStore.cs(StartUs), AnalysisPipeline.cs(Stage 11 연결·VerifiedPromotions), Program.cs(CLI 노출)
contracts_or_ADR_changes: DB 스키마 v2 유지(coverage에 status='VERIFIED'·policy_version='stage11-v1' 추가 사용 — CANDIDATE와 병존). 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test → 성공(334/334, 건너뜀 0, 2회 연속)
  - git commit/push → 성공(1f94738, main = origin/main)
tests_passed / failed / not_run: 334 / 0 / 0 (dotnet test 실측, 병렬화 비활성화)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(분석 파이프라인 읽기 전용), INV-01~07 유지(GA-006 fail closed, 승격 최소 조건 미충족 CANDIDATE 유지), 곧바로 Verified 승격 없음(dense 재검증 통과분만 — PRD §8.2·next3 §7)
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 간섭), fpcalc 멀티트랙은 첫 트랙만(실측), Stage 4 미연결로 지문이 전체 대상 실행, Stage 9 프레임 매칭 O(N·M)(10만+ 실측 보강 필요), Stage 8 임계값·Stage 9~11 threshold 24·dense probe 상수(±2s·10fps·비율 0.8)는 합성 실측 기준 실험 기본값, Stage 11 세그먼트 교집합 재검증 비용은 커버 스킵으로 완화(스케일 실측 보강 필요)
resume_from_exact_step: P1-013 Stage 12(트랙·품질 비교) 착수 — 재료 media_streams(TrackVerifier 준비됨)·quality 테이블(스키마 확인), 상충 시 REVIEW/HOLD. 상세 CP-049
next_task: P1-013 Stage 12 → Stage 13/14 확장 → GUI 연결 - P1-014~016, GATE B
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
