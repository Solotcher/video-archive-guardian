# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1 개발 (next3.md — P1-013 통합 분석 파이프라인 Stage 6~10 완료)
active_task: P1-013 Stage 11(후보 경계 정밀 분석) 착수 전
state: 진행 (Stage 2·5·6·7·8·9·10 완료, Stage 11~12·13/14 확장·GUI 잔여)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-048 (P1-013 Stage 7~10 완료, HEAD c63444e)
last_completed_task: P1-013 Stage 6~10 — Stage 6 오디오 지문 연결(6dbeb6c), Stage 7 영상 지문 LSH 후보 검색(b351c7d), Stage 8 교차 검증·상충 분류(e020e43), Stage 9 시간축 정렬→match_spans(ec93d2e), Stage 2 완성 media_streams 기록(e9a43b4), Stage 10 부분 중복 CANDIDATE 구간→coverage(c63444e). 상세·판정: docs/checkpoints/CP-048-p1013-stage7-10.md
changed_files(세션): AnalysisPipeline.cs(Stage 6~10 연결), AudioFingerprinter.cs(GetCached 공개·경로 폴백), VisualFingerprinter.cs(ParamsHash 공개), 신규 7개(FingerprintCandidateSearcher·CrossValidator·SpanAligner·FrameHashStore·VisualHitMatcher·MediaMetadataStore·SpanCoverageWriter), CLI(후보·상충 노출), 테스트 4개 파일 신규
contracts_or_ADR_changes: DB 스키마 v2 유지(media_streams·match_spans·coverage·quality 기존 테이블 사용, 신규 상태값 FINGERPRINT_CANDIDATE·CROSS_VERIFIED/CONFLICT/INCONCLUSIVE). 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test → 성공(320/320, 건너뜀 0, 2회 연속)
  - git commit/push → 성공(c63444e, main = origin/main)
tests_passed / failed / not_run: 320 / 0 / 0 (dotnet test 실측, 병렬화 비활성화)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(분석 파이프라인 읽기 전용), INV-01~07 유지(GA-006 fail closed: 길이 근거 없으면 커버리지 기록 금지), 후보→Verified 즉시 승격 없음
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 간섭), fpcalc 멀티트랙은 첫 트랙만(실측), Stage 4 미연결로 지문이 전체 대상 실행, Stage 9 프레임 매칭 O(N·M)(10만+ 실측 보강 필요), Stage 8 임계값·Stage 9/10 threshold 24는 합성 실측 기준 실험 기본값
resume_from_exact_step: P1-013 Stage 11(후보 경계 정밀 분석) 착수 — 재료 coverage(CANDIDATE)·match_spans·media_streams, 승격 최소 조건 설계 선행. 상세 CP-048
next_task: P1-013 Stage 11~12 → Stage 13/14 확장 → GUI 연결 - P1-014~016, GATE B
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
