# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1 개발 (next3.md — P1-013 전체 + P1-015 + P1-014(타임라인 포함) + P1-016 v1 + GATE B 잔여 + Stage 8 오프셋 검색 완료)
active_task: GATE B 독립 검수 요청(사용자 수동 상호작용 검증 잔여 — 자동화 가능 작업 전부 완료)
state: 진행 (GATE B 검수 요청 문서 완성 — 수동 검증 후 독립 검수, 이후 GATE A 재검수 → GATE C)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-056 (Stage 8 오프셋 검색 확장 완료, HEAD 87842d0)
last_completed_task: Stage 8 오프셋 검색 확장(CompareAudioWithOffset — 양방향 오프셋 최적 매치율·최소 겹침 가드, 시작 오프셋 클립 탐지 가능 — CP-053 한계 해소, 코퍼스 StartOffsetClip 종단 실측 recall 1.0·경계 오차 1.4s, 87842d0). 상세·판정: docs/checkpoints/CP-056-offset-search.md
changed_files(세션): CrossValidator.cs(오프셋 검색), CorpusEvaluation.cs(StartOffsetClip), 신규 2개(P1013dOffsetSearchTests 6건·P1016CorpusTests 갱신)
contracts_or_ADR_changes: DB 스키마 v2 유지. 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test → 성공(374/374 Category!=Load + RGA002 단독 4/4 + 부하(Category=Load) 실측 완료)
  - git commit/push → 성공(87842d0, main = origin/main)
tests_passed / failed / not_run: 374(+4) / 0 / 0 (dotnet test 실측; 장시간 soak·다중 HDD·DB 장애 실측은 미실측 — next3 §10)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13도 읽기 전용 dry-run), INV-01~07 유지(트랙 충돌 자동 처리 금지 INV-02, 내용 미검증 HOLD, GA-006 길이 근거), 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007)
known_risks_or_blockers: 실물리 타 볼륨 실측 미검증(resolver 주입 대체), PDQ 채택 보류, RGA-002 rename PoC 간헐 실패(백신 간섭 — 전체 부하 시 재현·단독 통과), fpcalc 멀티트랙은 첫 트랙만(실측), Stage 4 미연결로 지문이 전체 대상 실행, Stage 9 프레임 매칭 O(N·M)(10만+ 보강 필요), 저해상도(160×90) 합성 VMAF 절대값은 모델 스케일 밖(실측 52~55 — 실물 해상도 캘리브레이션 필요), 품질 측정 구간 10s 상한(샘플링), Stage 9~11 threshold 24·dense probe 상수·Stage 13 완전 커버 상수(0.95+잔여 1.5s)·코퍼스 gradients 상수는 합성 실측 기준 실험 기본값, testsrc2 자기유사성 역방향 오탈 커버(실측 — Stage 13 REVIEW로 방어), 오디오 오프셋 검색 범위 64청크(~2분) 상한(CP-056), 스캔 비선형(5만 파일 파일당 30ms — AUDIT-003 보강), 장시간 soak·다중 HDD·DB 장애 실측 미실측(next3 §10 미검증 표기)
resume_from_exact_step: GATE B 독립 검수 요청 — 사용자 수동 상호작용 검증(GUI 분석 실행·타임라인 확인) 후 docs/gate/GATE-B-SUBMISSION.md로 요청. GATE B 통과 시 GATE A 재검수 → GATE C. 후속: 스캔 비선형 보강(AUDIT-003)·비교 재생 화면(의존성 승인 후)·오프셋 검색 범위 재조정. 상세 CP-056
next_task: GATE B 독립 검수 → GATE A 재검수 → GATE C (next3 §11·12)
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
