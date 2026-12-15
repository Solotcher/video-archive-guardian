# TASK T053: multi-file planner / review

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: T021, T030, T051, T052 (완료). PRD §20.2 T053 — 검증: **direct proof, conflicts, no cascading removal**
- 근거: PRD §8.3(coverage·S 고정·연쇄 금지), §10.3 전체 게이트, §8.4 필수 판정 예시, INV-02·03, M13 확장

## 목표

콘텐츠 매칭 증거(coverage·트랙·품질)로 다대다 보존 계획을 판정한다. **격리 실행은 없다** — 판정 계획만 생성(실행은 T030 SafeExecutor가 승인 계획으로 수행).

## 허용 수정 범위

- `src/Archive.Application/MultiFilePlanner.cs`, `tests/Unit/MultiFilePlannerTests.cs`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 연쇄 격리 금지 — keeper가 격리 예정이면 그 keeper에 의존한 후보는 Hold(KEEPER_CHANGED, INV-03)
- Unknown/고유 구간을 격리 가능으로 판정 금지 (INV-01)
- 고유 트랙 파일 격리 금지 (INV-02)
- 세그먼트 체인(A-B-C)을 'A-C 동치'로 추론 금지 — C는 C에 대한 직접 coverage 증거가 필요 (INV-03)

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. 판정 규칙(§10.3.4): coverage Unknown 있음 → Hold(UNKNOWN_GAP); ratio<1.0 → Conflict(UNIQUE_VIDEO); tracks.HasUniqueTrack → Conflict(TRACK_MISMATCH); tracks/quality null → Hold(증거 없음); SuperiorB/Tie → QuarantineCandidate(CONTENT_MATCH); ParetoEqual/SuperiorA → Conflict(QUALITY_CONFLICT)
2. 다중 관계: 하나라도 QuarantineCandidate면 격리 후보
3. 2단계 패싱(연쇄 금지): keeper 미선언 → Hold(KEEPER_CHANGED); keeper가 Conflict/Hold가 되면 의존 후보 Hold
4. declaredKeepers는 Keep(KEEPER)

## 검증 조건 (완료 판정, TDD)

RED(9/9 실패)→GREEN(PRD §8.4 예시 기반):
1. full coverage+동일 트랙+keeper 우위 → 후보 QuarantineCandidate, keeper Keep
2. partial coverage(0.85) → Conflict(UNIQUE_VIDEO)
3. Unknown 존재 → Hold(UNKNOWN_GAP)
4. 해설 오디오(고유 트랙) → Conflict(TRACK_MISMATCH) — 두 파일 보존
5. 품질 트레이드오프 → Conflict(QUALITY_CONFLICT)
6. quality null → Hold
7. **INV-03 연쇄 금지**: A keeper, B 격리 후보, C의 keeper=B → C Hold(KEEPER_CHANGED)
8. 다중 관계 중 하나라도 통과 → 격리 후보
9. keeper 미선언 → Hold
