# CP-057 — N4-00 기준선 정합·안전 회귀 완료 (2026-12-17)

> next4.md §3 N4-00. 시작 HEAD `cfa0635`. **자동 커밋 금지(next4 §1.7) — 변경사항은 사용자 승인 후 커밋 대기.**

## 완료 내용 (TDD — RED 3건 재현 → GREEN)

- **AUDIT-004-D1 안전 결함 해소** — `TrackVerifier.VerifyTracks(..., IReadOnlyList<TrackPresence>)`:
  증거 수 일치 + Different 부재 시 Unknown·OnlyInA·OnlyInB 증거까지 Same으로 승격되어
  `AudioContentVerified=true`가 되던 결함(RED 재현 3건). GREEN: **모든 대응 트랙 증거가 실제 Same일
  때만 완전 검증** — Different 격상 유지, Unknown/누락/중복 대응 fail closed(aggregate=null).
  영향 경로(Stage 12→13 HOLD) 전체 회귀 무영향 확인.
- **문서 정합**: README 14행 오래된 "Phase 1 사용자 승인 대기" → "MVP 구현 완료 — GATE B 검수 대기";
  GATE-B-SUBMISSION 테스트 수 갱신(374+4), 조건 4 "부분 충족" 정정(UniqueObserved 실제 검증 미수행
  — N4-03 범위), 시작 오프셋 한계 해소 갱신. 이전 시점 기록(CP-054~056) 소급 변경 없음.
- **CP-056 증거 종류 분리**(AUDIT-004 §3): StartOffsetClip 검출 = 오디오 오프셋 검색 Same(Stage 8) +
  비주얼 매칭(Stage 9~11) 양쪽 근거 — 오디오만으로 오인하지 않도록 명시.
- **AUDIT-004 신규 작성** — 결함 ID AUDIT-004-D1(해소).
- **지시서 저장**: docs/next4.md(VAG_NEXT4_WORK_PLAN_2026-12-17.md 복제).

## 실측

- RED: Audit004TrackEvidenceTests 3/6 실패 재현(복수+Unknown·단일 Unknown·OnlyIn 혼입).
- GREEN: 신규 6건 + 기존 GA-007·AUD-007 12건 = 18/18.
- 회귀: `dotnet test tests\Unit --filter "Category!=Load"` → **380/380**(12m55s, exit 0).
  RGA002 단독 → **4/4**(exit 0). 중복 집계 없음(RGA002는 380에 미포함 — 합계 384).
- GUI: 변경 없음(기존 언슬롭 UI 유지).

## 한계·미완료

- N4-00의 Load 카테고리는 미실행(별도 실측 — next4 §1.5).
- StartOffsetClip의 CROSS 근거 상세 로그는 AUDIT-004 §3 기술 서술로 대체(코퍼스 DB 로그 덤프 미수행
  — 코퍼스 테스트 통과가 매칭 증거).

## 변경 파일 (미커밋 — 승인 대기)

- src/Archive.Application/CoverageVerifier.cs (TrackVerifier fail closed)
- tests/Unit/Audit004TrackEvidenceTests.cs (신규 6건)
- README.md, docs/gate/GATE-B-SUBMISSION.md, docs/next4.md(신규), docs/audit/AUDIT-004.md(신규)
- docs/checkpoints/CP-057-n400-baseline.md(신규), docs/STATUS.md

## 다음 카드

- **N4-01** — 스캔 비선형 병목 해소(1만/5만 fixture 원인 실측 → 배치/인덱스 개선 → 전후 비교).
