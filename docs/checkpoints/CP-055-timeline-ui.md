# CP-055 — P1-014 잔여 타임라인 비교 화면 완료 (2026-12-16)

## 완료 내용 (TDD — RED 실측 후 구현)

- **타임라인 비교 화면**(next3 §460) — 커밋 7a679a5: `TimelineViewModel` + MainWindow 타임라인 패널.
  - 구간 유형별 표시: **VERIFIED**(정밀 검증)·**CANDIDATE**(후보)·**UNKNOWN**(미분석) — Unknown은
    IntervalSet 차집합으로 산출되며 실제 미커버 구간으로 분리 표시(실측: [8.0~10.5s]·[11.5~12.0s] 2구간).
  - "고유 구간"은 검증된 불일치가 필요하나 불일치 검증은 미수행 → Unknown에 포함(INV-01 정직 표현).
  - 실제 길이(GA-006)로 클립 — 구간이 전체 길이를 벗어나지 않음(테스트 강제).
  - **동일 시간축 탐색** — match_spans 오프셋으로 A→B 시각 매핑(세그먼트 밖은 null — 매핑 불가 표시).
    ComparePreviewViewModel 재사용(기존 구조 유지).
  - MainWindow: 버전 선택 콤보박스(partial-duplicate 커버리지 보유 버전만), 구간 목록, A→B 매핑 입력·결과.
- **실제 앱 시작 검증** — dotnet run 프로세스 12초 유지 실측.
- 회귀: **368/368(Category!=Load, 11m25s)** + RGA002 단독 4/4. 부하 실측(Category=Load)은 별도
  실행 — 1만·5만 완료(CP-054).

## 판정·한계 기록 (Ruling)

- **Ruling: "고유 구간"은 Unknown으로 표기** — 불일치 검증(UniqueObserved)이 미수행되므로 검증된
  고유 구간이 없다(INV-01 — 미분석을 고유로 판정 금지). 잘못되면: 미분석 구간을 고유로 오인해
  보존 판단 오염.
- **Ruling: Unknown은 연속 단일 구간이 아니라 미커버 구간별로 분리 표시**(실측: VERIFIED-CANDIDATE
  사이·끝단 2구간) — 구간 경계 정보를 보존한다. 잘못되면: 경계 정보 손실.
- **한계: 비교 재생 화면(A/B 동기화 재생)은 미구현** — 미디어 재생 엔진이 신규 의존성(LibVLC 등)을
  요구하며 next3 §44 "신규 의존성 임의 변경 금지"로 보류. 구간 확인은 타임라인·매핑 탐색으로 대체.
- **한계: 회귀 필터 주의** — 부하 테스트(Category=Load)는 `Category!=Load`로 제외해야 회귀 시간이
  유지된다(FQN 필터로 돌리면 5만 파일 스캔 25분+ 포함 — 실측 확인).

## 다음 세션 재개 위치

1. **GATE B 독립 검수 요청** — 사용자 수동 상호작용 검증(GUI 분석 실행·타임라인 확인) 후
   docs/gate/GATE-B-SUBMISSION.md로 요청. GATE B 통과 시 GATE A 재검수 → GATE C.
2. 후속 과제: Stage 8 오프셋 검색 확장(시작 오프셋 클립), 스캔 비선형 보강(AUDIT-003),
   비교 재생 화면(의존성 승인 후), P1-016 부하 확장.

## 세션 상태

- HEAD = 7a679a5 = origin/main (푸시 실측). 테스트 **368/368(Category!=Load)+RGA002 단독 4/4**.
- 신규: TimelineViewModel·TimelineSegment, P1014bTimelineTests(4건). MainWindow 타임라인 패널.
