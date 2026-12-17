# CP-061 — N4-03 부분 완료·중간 삽입 BLOCKED (2026-12-17)

> next4.md §3 N4-03. 시작 HEAD `03c584d`. **커밋 금지 유지 — 사용자 승인 대기(N4-02분 포함).**

## 완료 내용 (TDD)

- **`DiscrepancyVerifier` 확정**(CP-060에서 이어서): match_spans 공백을 1초 창 dense(10fps) 관측,
  매칭 ≤20% 창만 UNIQUE_OBSERVED 기록(연속 병합), 상대 범위 밖 COUNTERPART_OUT_OF_RANGE,
  혼합 결과·디코딩 오류·60s 상한 초과 Unknown 유지(fail closed), A/B 방향별 소유 버전 기록,
  근거 quality n403-v1 기록, 쌍당 교체 멱등. 파이프라인 Stage 11 이후 연결 완료.
- **공백 기준 정정(실측)**: 공백 계산을 spans 기준에서 **검증된 커버리지(VERIFIED+CANDIDATE) 기준**으로
  정정 — Stage 11이 spans보다 넓게 승격할 수 있어 spans 기준 계산은 VERIFIED와 겹치는 오류 재현(실측).
- **Timeline UI**: UNIQUE_OBSERVED 표기 추가 — "고유 확인(비교 대상 기준)" + 색 점(#5B8DEF).

## 실측 결과

| 시나리오 | 결과 |
|---|---|
| A 앞 5초 추가(B=A[5..12]) | ✅ 고유 관측 — 1초 창 3개(0..3s) 고유, 창 미달 잔여(3.0~5.0s)는 **Unknown 유지**(next4 §87 "관측 범위를 넘어 채우지 않는다") |
| 동일 복제본 | ✅ 고유 0건 |
| 구간 분리·길이 제약 | ✅ UNIQUE ↔ VERIFIED/CANDIDATE 비겹침, 길이 내 |
| **중간 삽입(B=A[0..5]+A[8..12])** | ⛔ **BLOCKED** — 아래 근거 |

## BLOCKED 근거 — 중간 삽입(next4 §3 명시 시나리오)

진단 실측: `CROSS_INCONCLUSIVE fpA=10 fpB=15 spans=0`
- Stage 8 오프셋 검색은 **단일 오프셋** 최적 매치율 방식 — 중간 삽입은 삽입 이후 시프트로 어느 오프셋에서도
  0.9 미달(~0.55) → Uncertain → CROSS_INCONCLUSIVE → Stage 9(SpanAligner CROSS_VERIFIED 전용) 스킵.
- **Stage 9 확장 실측(되돌림)**: CROSS_INCONCLUSIVE 쌍을 비주얼 LSH 정렬에 포함했더니
  ①무관 정적 화면 쌍(smptebars vs gray — 오디오 없음)이 VERIFIED 오염(오디오 지문 존재 조건으로 해소)
  ②그러나 **기존 정답 쌍의 경계 오차 악화 2건(5.9s·5.0s)**이 재현되어 되돌림.
- 결론: 중간 삽입 관측에는 **Stage 8/9 설계 변경(piecewise 정렬·partial match 상태 분리)이 선행**되어야
  하며 이는 next4 §2 승인 범위를 넘는 설계 결정 — 사용자 결정 요청. next4 §1.5 임계값 완화 없이
  근거 명시 Skip으로 처리(테스트에 CP-060 참조 명시).

## 기타 정정

- Timeline 관측 테스트 기대값 정정 1건(Unknown이 VERIFIED·CANDIDATE 사이+끝단 2구간으로 분리 — 실제
  정확 동작, Single 기대 오류), Stage 5/6 교체 후 N402 테스트 CreateVideo 시그니처 정정.
- RGA-002 간헐 실패 1회 재현(단독 통과 — 알려진 위험).

## 다음 세션 재개 위치

1. **사용자 결정** — 중간 삽입 관측을 위한 Stage 8/9 설계 변경(piecewise 정렬) 진행 여부.
2. **N4-04~10** — 대규모 검색 보강·PDQ 실험·비교 재생(LibVLC 승인)·실해상도 품질·RGA 환경 검증·
   부하 체계·통합 검수 패키지.
3. GATE B 검수 — 고유 검증은 앞/뒤 추가 시나리오까지 실측 완료, 중간 삽입은 BLOCKED로 명시.

## 세션 상태

- HEAD = 03c584d = origin/main. 테스트 **391/391(Category!=Load, skip 1 — 근거 명시)+RGA002 단독 4/4**.
- 미커밋: N4-02분 + N4-03분(DiscrepancyVerifier·테스트·Timeline 표기·CP-060·CP-061).
