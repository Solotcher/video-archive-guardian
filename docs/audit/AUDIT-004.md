# AUDIT-004 — N4-00 기준선 정합 및 신규 안전 회귀 (2026-12-17)

> next4.md §3 N4-00. 시작 HEAD `cfa0635`, 기준 체크포인트 CP-054~056. 이전 감사(AUDIT-001~003) 원문 보존.

## 1. 문서 수치·한계 대조 결과

| 문서 | 발견 | 조치 |
|---|---|---|
| README.md | 14행 "Phase 1 구현은 사용자 승인 대기" — 오래된 상태 | **정정**: "읽기 전용 MVP 구현 완료 — GATE B 독립 검수 대기" + GATE-B-SUBMISSION·next4 링크 |
| GATE-B-SUBMISSION.md | 조건 9 테스트 수 358+4 (오래됨) | **갱신**: 374+4(2026-12-17 재확인, Category!=Load 구분 명시) |
| GATE-B-SUBMISSION.md | 조건 4 "고유 및 Unknown 구간 구분 — 충족" | **정정**: "부분 충족" — UniqueObserved는 구조상 존재, 실제 불일치 검증은 미수행(현재 Unknown만 생성, N4-03 범위) |
| GATE-B-SUBMISSION.md | 미검증 목록의 "시작 오프셋 클립 미탐지" | **해소 갱신** — CP-056 CompareAudioWithOffset(코퍼스 종단 실측 recall 1.0·경계 오차 1.4s), 검색 범위 64청크 상한 유지 명시 |
| STATUS.md | 세션 기록은 CP 기준으로 최신 유지 | 소급 변경 없음 — N4-00 완료 시 CP-057로 갱신 |

이전 시점 기록(CP-054~056)은 소급 변경하지 않았다(§1.6).

## 2. 신규 안전 결함 AUDIT-004-D1 — TrackVerifier 오디오 증거 승격

**결함(RED 재현 3건)**: `TrackVerifier.VerifyTracks(tracksA, tracksB, IReadOnlyList<TrackPresence>)`에서
증거 수가 B 오디오 트랙 수와 일치하고 Different가 없으면 **Unknown·OnlyInA·OnlyInB 증거까지
Same으로 승격**되어 `AudioContentVerified=true`가 되었다. 실측 재현:
- 증거 [Same, Unknown](오디오 2개) → AudioContentVerified=true (결함)
- 증거 [Unknown](오디오 1개) → AudioContentVerified=true (결함)
- 증거 [Same, OnlyInA] → AudioContentVerified=true (결함)

**영향 경로**: Stage 12(TrackQualityComparer·quality JSON audioContentVerified) → Stage 13
(PartialDuplicatePlanner — audioContentVerified=false일 때 HOLD) → HOLD를 지우는 오류 가능.
fpcalc 첫 트랙 제한(멀티트랙에서 2번째 트랙 증거가 항상 부재)과 결합하면 멀티트랙 파일에서
미검증 오디오를 검증됨으로 승격할 수 있었다.

**수정(GREEN)**: 모든 대응 트랙의 증거가 실제 Same일 때만 AudioContentVerified=true.
- Different 증거 → Different 격상(기존 유지), verified=false
- Unknown/OnlyIn 증거 혼입 → aggregate=null(미검증) — 메타만으로 판정, verified=false
- 증거 수 불일치 → 기존대로 미검증
- 회귀: 신규 6건(Audit004TrackEvidenceTests) + 기존 GA-007·AUD-007 12건 — **18/18 통과**
- 전체 회귀: 380/380(Category!=Load) — Stage 12·13 경로 무영향 확인

**분류**: fpcalc 첫 트랙 제한과 별개의 안전 결함. 해소.

## 3. CP-056 증거 종류 분리 — StartOffsetClip 검출 근거

StartOffsetClip(A[5..12]) 코퍼스 검출은 두 증거가 함께 성립한다 — 어느 하나를 오디오 검증 성공으로
오인하지 않는다:
1. **오디오**: Stage 8 `CompareAudioWithOffset` — 오프셋 +5s 청크 대응에서 Same 판정(단위 실측:
   P1013dOffsetSearchTests 6건 — 오프셋 발견·역방향·이종 오판 방지·최소 겹침 가드·저정보 guard·범위 초과)
2. **비주얼**: Stage 9~11 — 프레임 히스토그램 오프셋 가설(+5s) → match_spans → VERIFIED 승격
   (경계 오차 1.4s 실측 — 오디오 근거가 아닌 비주얼 dense 관측)
3. **CROSS 상태**: candidate_edges CROSS_VERIFIED = 위 1의 오디오 판정 결과. 비주얼만으로 검증된
   것이 아님을 명시한다.

한계 유지: 오디오 오프셋 검색 범위 64청크(~2분) 상한, fpcalc 첫 트랙만 분석(멀티트랙 증거 부재).

## 4. 기준선 확인

- P1-000 파일 변경 잠금, INV-01~07, FileMutationGate — 변경 없음 유지(전체 회귀 통과).
- 회귀: `dotnet test tests\Unit --filter "Category!=Load"` → **380/380 통과**(12m55s).
  `dotnet test --filter "FullyQualifiedName~RGA002"` 단독 → **4/4 통과**.
  중복 집계 명시: 위 두 실행은 별개 필터 — RGA002 4건은 Category!=Load 380에 미포함(합계 384).
- 실패·건너뜀 0건. 미실행: Load 카테고리(별도 실행), 장시간 soak 등 — next4 §10 원칙대로 미검증 표기.
