# TASK T051: coverage / track verification

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: T050 (완료), T010 (Domain Interval/IntervalSet 재사용). PRD §20.2 T051 — 검증: **unique/unknown propagation, tracks**
- 근거: PRD §8.2(경계·gap·Unknown partition·트랙 구분), §8.3 Coverage(A|S), M11 CoverageVerifier, INV-01(unknown 누수 금지)·INV-02(고유 트랙 자동 처리 금지)

## 목표

정렬 가설(T050)을 시간축 커버리지로 확정한다: Verified/Unknown partition(누수 없음), 트랙 보존 비교(구분 상태 + INV-02 플래그).

## 허용 수정 범위

- `src/Archive.Application/CoverageVerifier.cs`, `src/Archive.Application/TrackVerifier.cs`, `tests/Unit/`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 히트 사이 무조건 연결 금지 — 간격 ≤ maxGap일 때만 연결, 초과는 Unknown (PRD §8.2 "짧은 gap 자동 무시 금지")
- 세그먼트 경계를 '검증된 경계'로 표기 금지 — 히트 시각 기준 보수적 하한이며 경계 정밀화는 후속
- 트랙 비교 정보 부족 시 Same 판정 금지 — Unknown(fail closed)

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. `CoverageVerifier.Verify(segments, hitTimesA, totalLengthUs, maxGapUs)`:
   - 세그먼트 내 인접 히트 간격 ≤ maxGap이면 [tA_first..tA_last] 연결, 초과 지점에서 분리(사이는 Unknown)
   - Verified = 연결 구간 합집합(IntervalSet 재사용), Unknown = [0,total) − Verified
   - CoverageRatio = verified.TotalLengthUs/total — total=0이면 null(측정 불가, 0 아님 — INV-01)
2. `TrackVerifier.VerifyTracks(tracksA, tracksB)`: 유형별(Video/Audio/Subtitle) 존재·속성 대조 → Same/OnlyInA/OnlyInB/Different/Unknown; HasUniqueTrack = 한쪽에만 있는 보존 대상 트랙 존재(INV-02)

## 검증 조건 (완료 판정, TDD)

RED(8/8 실패)→GREEN:
1. 연속 히트 커버 → Verified 합집합, Unknown = 잔여
2. 히트 간격 초과 gap → Unknown 분리(연결 금지 — INV-01)
3. 세그먼트 0 → 전체 Unknown, ratio 0.0
4. ratio 계산 검증
5. total=0 → ratio null(측정 불가)
6. partition 완결성: Verified∪Unknown = 전체, 교집합 없음
7. 트랙: 영상 동일 + 오디오 상이 구분
8. 트랙: A에만 자막 → HasUniqueTrack(INV-02)
