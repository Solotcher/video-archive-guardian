# TASK GA-006: Coverage 및 실제 검증 구간 사용

- 상태: 완료 (2026-12-16, TDD RED→GREEN)
- 선행: GA-005 (완료). PRD §20.2(next2.md) GA-006
- 근거: PRD §8.2(커버리지), §8.3(다중 파일 판정), AUD-006 연계

## 구현 요약

1. **비율 분리** (`CoverageVerification`): `CoverageRatio`(후보 기준)와 `VerifiedCoverageRatio`
   (정밀 검증 기준, 현재 단계는 항상 0.0) 필드 분리. 후보 일치 구간을 정밀 검증 구간으로 해석하지 않는다.
2. **MultiFilePlanner.Judge 게이트 재배열**:
   - Unknown gaps → Hold(UNKNOWN_GAP)
   - **UniqueObservedIntervals 비어있지 않음 → Conflict(UNIQUE_OBSERVED)** — 격리 후보 판정 금지
   - **VerifiedCoverageRatio < 1.0 → Hold(VERIFICATION_PENDING)** — 실제 보존 여부는
     VerifiedIntervals 합집합 기준. 정밀 검증(L6 후속 통합) 미수행 상태의 안전한 표현.
   - (기존) CoverageRatio < 1.0 → Conflict(UNIQUE_VIDEO) — 정밀 검증 완료 이후 케이스
   - 콘텐츠 후보가 자동 격리 실행으로 연결되지 않는 기존 정책 유지(PlanGate EXACT_MATCH 전용)
3. **A/B 길이 입력·검증** (`CoverageVerifier.Verify`): `durationBUs` 필수 파라미터화.
   - 세그먼트: AStart≥0·AEnd≤A길이·BStart≥0·BEnd≤B길이·오프셋 대응(BStart−AStart==Offset·BEnd−AEnd==Offset)
     위반 시 InvalidOperationException(fail closed) — 영상 길이와 증거 길이 불일치 거부
   - 히트: TimeBUs < 0 또는 ≥ B길이 → 거부(기존 A축 필터에 B축 추가)
4. **세그먼트 간 연결 금지**: 히트를 세그먼트별로 분리해 구간을 생성하고(세그먼트 내 단조성·maxGap 정책 유지),
   세그먼트 경계를 넘는 maxGap 연결을 금지한다. 겹치는 구간만 IntervalSet으로 병합(합법적 중복).

## 검증 (TDD)

RED(API 부재 컴파일 실패)→GREEN:
1. 높은 Candidate 커버리지(0.9)에도 VerifiedIntervals 비어 있고 VerifiedCoverageRatio=0.0
2. CoverageRatio=1.0 + Verified 비어 있음 → 격리 후보 아님(Hold VERIFICATION_PENDING)
3. UniqueObserved 존재(+Verified full) → 격리 후보 판정 금지
4. 서로 다른 세그먼트의 히트가 짧은 간격(≤maxGap)으로 경계를 넘어도 2개 구간으로 분리 유지
5. B 음수·B 범위 초과 히트 거부, 유효 히트만 반영
6. 영상 길이와 증거(세그먼트) 길이 불일치 → 거부
7. 세그먼트 A/B 대응이 오프셋과 불일치 → 거부

테스트 233/233. 기존 테스트 갱신: Verify 호출부 durationBUs 추가, Aud006 클리핑 테스트는
세그먼트가 실제 길이 내로 수정(세그먼트 초과는 이제 fail closed), MultiFilePlannerTests partial_coverage는
Conflict→Hold(VERIFICATION_PENDING)로 기대 갱신(정책 변경 반영), FullCoverage 헬퍼에 VerifiedCoverageRatio: 1.0.
