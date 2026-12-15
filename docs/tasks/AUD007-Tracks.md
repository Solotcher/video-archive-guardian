# TASK AUD-007: 트랙 보존 판정 보강

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: AUD-006 (완료). PRD §20.2(next.md) AUD-007
- 근거: PRD §8.2(영상 동일/오디오 상이 구분), §10.3.3(보존 범위 분리 확인), INV-02, M11

## 목표

TrackPresence.Different·Unknown 상태의 격이 후보 판정을 금지하고, **오디오 내용 검증 결과(evidence)**를 입력받아 메타데이터만으로 내용 동일을 확정하지 않도록 보강한다.

## 허용 수정 범위

- `src/Archive.Application/CoverageVerifier.cs`(TrackVerifier), `src/Archive.Application/MultiFilePlanner.cs`, `tests/Unit/`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- TrackPresence.Different·Unknown 상태에서 격이 후보 판정 금지
- 메타데이터(코덱·채널·언어) 일치만으로 오디오 내용 동일 확정 금지 — 내용 검증 결과 없으면 Hold
- 메타데이터 누락과 트랙 부재 혼동 금지 (Unknown vs OnlyIn)

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. `TrackVerifier.VerifyTracks(tracksA, tracksB, audioContentEvidence: TrackPresence? = null)`:
   - evidence=Different → 오디오 Different 격상(동일 코덱이지만 내용 다름 구분)
   - evidence=Same → AudioContentVerified=true(내용 검증됨)
   - evidence 없음 + 메타 Same → Same이되 AudioContentVerified=false — **자동 격이 근거 불충분**
   - HasUncertainTrack: Video/Audio/Subtitle 중 Unknown 존재(INV-02 확장)
2. `MultiFilePlanner`: HasUniqueTrack 또는 HasUncertainTrack → Conflict(TRACK_MISMATCH); AudioContentVerified=false && Audio==Same → Hold(TRACK_CONTENT_UNVERIFIED); evidence=Different → Conflict(TRACK_MISMATCH)
3. reason codes: TRACK_CONTENT_UNVERIFIED 추가(PRD §15 최소 집합 확장 — INV-02 관련)

## 검증 조건 (완료 판정, TDD)

RED(6/6 실패)→GREEN:
1. Tracks.Video=Unknown → 격이 후보 불가(Conflict/Hold)
2. 메타데이터만 일치(evidence 없음) → Hold(TRACK_CONTENT_UNVERIFIED)
3. 오디오 지문 검증 Different → Conflict(TRACK_MISMATCH) 격상
4. 오디오 지문 검증 Same → 격이 후보 유지
5. 다중 오디오 트랙 대응: 언어 기준 정렬 대응(kor 2ch vs kor 6ch → Different)
6. 메타데이터 누락 ≠ 트랙 부재(기존 회귀 유지)
