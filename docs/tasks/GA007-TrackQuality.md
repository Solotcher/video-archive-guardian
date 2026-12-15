# TASK GA-007: 트랙 및 품질 미검증 상태 처리

- 상태: 완료 (2026-12-16, TDD RED→GREEN)
- 선행: GA-006 (완료). PRD §20.2(next2.md) GA-007

## 구현 요약

1. **트랙 정렬 재작성** (`TrackVerifier.Compare`): SortStable의 "비교 쌍 교환" 방식 폐기 →
   각 목록 전체를 언어·코덱·채널 키로 정렬한 뒤 인덱스 대응. 트랙 순서가 바뀌어도 동일 구성이면 Same.
   미확인 속성(null codec → Unknown)과 트랙 없음(빈 목록 → Same) 분리 유지.
2. **오디오 내용 증거 트랙별 분리**:
   - 기존 단일 증거 오버로드: 오디오 트랙이 정확히 1개일 때만 전체 검증 인정(복수 트랙에서는 미검증).
   - 신규 오버로드 `VerifyTracks(a, b, IReadOnlyList<TrackPresence>)`: 증거 수가 B 오디오 트랙 수와
     일치할 때만 전체 커버 인정 — 하나라도 Different면 Different 격상 + 미검증.
3. **품질 필수 항목 스키마** (`QualityComparator.RequiredDimensions = [resolution, bitrate, vmaf]`):
   - 측정 목록에서 빠진 필수 항목도 UnknownDimensions에 포함(이름 매칭: 완전 일치 또는 접두어).
   - margin 허용 범위 명시 (0, 1) — 범위 밖·NaN·Infinity는 Unknown 차원.
   - verdict: 유효 차원이 0개일 때만 Unknown, 유효 차원 존재 시 기존 Pareto 규칙 유지.
4. **플래너 게이트** (`MultiFilePlanner.Judge`):
   - UnknownDimensions > 0 → Hold(QUALITY_INCOMPLETE) — Superior/Tie를 보존 결정에 사용 금지.
   - RelationshipEvidence에 `UpscaleVerdict? Upscale = null` 추가: Suspected → Conflict(UPSCALE_SUSPECTED),
     Unknown(평가했으나 불명) → Hold(UPSCALE_UNKNOWN), null(미평가)은 기존 품질 게이트가 지배.
5. **업스케일 입력 검증** (`UpscaleAssessor.Assess`): NaN·Infinity·음수·비정상 margin → Unknown.

## 검증 (TDD)

RED(오버로드·필드 부재 컴파일 실패 + 행동 RED: 트랙 순서 오판, 단일 증거 만능, 필수 누락 미반영)→GREEN:
1. 트랙 순서 교환 → Same / 2. 복수 오디오+단일 증거 → 미검증 / 3. 트랙별 전체 Same → 검증 /
4. 동일 코덱·언어+내용 Different 1개 → Different 격상·미검증 / 5. 필수 누락 → UnknownDimensions≥2 /
6. 유효 1+Unknown → Hold(QUALITY_INCOMPLETE) / 7. 업스케일 의심 → 격리 후보 아님 / 8. 무효 수치 → Unknown

테스트 241/241(2회 연속). 기존 테스트 갱신: Aud008·QualityMetricsTests의 UnknownDimensions 기대값에
필수 누락 반영(정책 변경 — GA-007이 AUD-008의 "누락은 목록 부재로 표현" 확정을 재정의).
