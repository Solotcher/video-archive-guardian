# TASK T050: temporal alignment / piecewise

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: T042 (완료). PRD §20.2 T050 — 검증: **trim, split, repeat, drift fixtures**
- 근거: PRD §8.1 시간 정렬(offset 히스토그램 투표→RANSAC tB=a·tA+b, 기본 a≈1, piecewise monotonic 구간, 전쌍 DP 금지), M10 TemporalMatcher, §8.2 반열림 시간축

## 목표

프레임 매칭 히트 목록에서 오프셋 가설을 형성하고 piecewise 정렬 세그먼트를 산출한다. 속도 변형(a≠1)은 후보만이며 본 TASK는 a=1 고정(+드리프트는 piecewise로 흡수).

## 허용 수정 범위

- `src/Archive.Application/TemporalAligner.cs`, `tests/Unit/TemporalAlignerTests.cs`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 전쌍 시간축 DP(4시간 영상 전쌍) 금지 — 히트 기반 투표만
- 세그먼트를 '검증된' 상태로 표기 금지 — 정렬 가설이며 verified 판정은 T051(M11) 범위
- 반열림 [start, end) 위반 금지 (INV-01 연동)

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. RANSAC(1점 모델 a=1): 각 hit의 오프셋(tB−tA)을 모델로, inlier = |tB_i − tA_i − offset| ≤ tolerance. 전체 시도(hits ≤ 10k), 최대 inlier 모델 채택
2. piecewise: inlier hits를 tA 오름차순 정렬 → 직전 히트와 오프셋 차이 > tolerance면 세그먼트 분리
3. 세그먼트: A측 [tA_first, tA_last], B측 [tB_first, tB_last], OffsetUs — **히트 시각 기준**이며 경계 정밀화는 T051(L6) 과제
4. repeat: 서로 다른 오프셋 가설은 별도 세그먼트로 표현(반복 모티프)
5. 이상치: dominant 모델의 inlier만 세그먼트에 포함, outlier는 OutlierCount로 기록

## 검증 조건 (완료 판정, TDD)

RED(6/6 실패 확인)→GREEN:
1. trim: 오프셋 −3.6e9us 단일 세그먼트
2. split: 두 오프셋 그룹 → 세그먼트 2개
3. repeat: 두 오프셋 가설 별도 세그먼트
4. 잡음(±200ms) → tolerance 500ms 이내 단일 세그먼트 유지
5. 이상치 3개 제외 — dominant offset, inlier 20
6. 빈 hits → 세그먼트 0개
