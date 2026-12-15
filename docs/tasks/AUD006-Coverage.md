# TASK AUD-006: CoverageVerifier 정확성

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: AUD-005 (완료). PRD §20.2(next.md) AUD-006 — 검증: segments 실사용, A/B 양축, Unknown 분리
- 근거: PRD §8.2(verified/unique/unknown partition), §8.3 Coverage(A|S), M11, INV-01

## 목표

CoverageVerifier가 **정렬 세그먼트에 속하는 inlier 히트만** 사용하도록 수정하고, 4종 구간(후보 일치/정밀 검증/고유/Unknown)을 분리한다.

## 허용 수정 범위

- `src/Archive.Application/CoverageVerifier.cs`, `tests/Unit/CoverageVerifierTests.cs`, `tests/Unit/Aud006CoverageTests.cs`, `tests/Unit/MultiFilePlannerTests.cs`(헬퍼), 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 미분석 구간을 고유 구간(UniqueObserved)으로 판정 금지 (INV-01 — 고유는 불일치 검증 후에만)
- 정밀 검증을 수행하지 않고 Verified를 채우는 금지 (빈 목록으로 시작 — 정직한 표현)
- 세그먼트 밖 히트를 검증 근거로 사용 금지

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. 히트 필터: tA ∈ [AStart..AEnd] && |tB − tA − OffsetUs| ≤ offsetTolerance(기본 500ms) — 세그먼트 밖·오프셋 불일치 히트 제외
2. B 시각 단조성: 세그먼트 내 히트 중 tB가 감소하는(역행) 히트 제외
3. 범위 클리핑: tA가 totalLength 밖인 히트 제외, 구간은 total 내로 제한
4. CoverageVerification 확장: CandidateIntervals(히트 기반)/VerifiedIntervals(정밀 검증 후 — 본 단계 빈 목록)/UniqueObservedIntervals(불일치 검증 후 — 빈 목록, INV-01 보수)/UnknownIntervals
5. CoverageRatio: candidate 기준, 0~1 클램프

## 검증 조건 (완료 판정, TDD)

RED(6/6 실패)→GREEN:
1. 세그먼트 밖 히트는 후보에서 제외(20s 위치 Unknown)
2. 오프셋 불일치 히트 제외
3. B 시각 역행 히트 제외
4. 범위 밖 히트 클리핑
5. 4종 구간 분리 — Verified/Unique 빈 목록(정밀 검증·불일치 검증 미수행 정직 표현)
6. ratio 0~1 보장
+ 기존 CoverageVerifierTests 호환 유지(Verified→Candidate 이동), 전체 회귀 통과
