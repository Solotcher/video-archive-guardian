# CP-060 — N4-03 UniqueObserved 검증 진행 중 (2026-12-17)

> next4.md §3 N4-03. 시작 HEAD `03c584d`. **커밋 금지 유지 — 사용자 승인 대기(N4-00~02분 별도).**

## 상태: IN_PROGRESS (카드 경계 중단 — next4 §4)

## 완료된 부분

- **`DiscrepancyVerifier`**(신규, 컴파일 성공): Stage 11 이후 bounded 불일치 검증기.
  - CROSS_VERIFIED 쌍의 match_spans **공백(선행·중간·후행)**을 1초 창 단위 dense(10fps) 관측.
  - 창 내 매칭 ≤20% → **관측된 창만** coverage(status=UNIQUE_OBSERVED) 기록 — 연속 창 병합.
  - 상대 버전 범위 밖 대응 → COUNTERPART_OUT_OF_RANGE 사유.
  - 혼합 결과·디코딩 오류·프루브 미달 공백·60s 상한 초과분은 **Unknown 유지**(fail closed).
  - A/B 방향별 소유 버전에만 기록(방향별 증거 — next4 §87), 근거(알고리즘·구간·상대 버전·사유)는
    quality 테이블 n403-v1 행으로 기록. 쌍당 교체(멱등).
  - 파이프라인 연결 완료(Stage 11 이후), TimelineViewModel은 기존 VERIFIED/CANDIDATE/UNKNOWN 표기 유지
    (UNIQUE_OBSERVED 표기 추가는 다음 세션 — UI 잔여).
- **테스트 4건 작성**: 앞 추가 관측(통과), 중간 삽입(진행 중 — 디버깅 필요), 동일 복제본 무고유(통과),
  구간 분리·길이 제약(진행 중).

## 근본 원인 확정(2026-12-17 진단)

실측: `EDGES: CROSS_INCONCLUSIVE fpA=10 fpB=15 spans=0`

- 지문 생성(Stage 4 스케줄러)은 정상(fpA=10·fpB=15 — 영상 10프레임, 오디오+영상 15행).
- **Stage 8 오프셋 검색이 단일 오프셋 최적 매치율 방식이라 중간 삽입을 커버하지 못한다**: B=A[0..5]+A[8..12]는
  어느 단일 오프셋에서도 전체 청크가 정렬되지 않음(삽입 이후 시프트) — 최적 비율 ~0.55 → Uncertain →
  CROSS_INCONCLUSIVE → Stage 9(SpanAligner는 CROSS_VERIFIED만) 스킵 → spans·coverage 없음 →
  DiscrepancyVerifier 관측 불가.
- 이것은 next3 §8.1이 예측한 케이스: "비연속 편집·광고 삭제는 여러 piecewise monotonic 구간으로 표현".

## 해결 옵션(다음 세션 결정·구현)

| 옵션 | 내용 | 리스크 |
|---|---|---|
| **(a) Stage 9 확장(권장)** | SpanAligner가 CROSS_INCONCLUSIVE(오디오 Uncertain — 상충 아님) 쌍도 비주얼 LSH 후보로 정렬, spans confidence_flags에 `audio-unknown` 표기. 오디오 상충(CROSS_CONFLICT)은 계속 제외 | "서로 무관하지만 유사한 정적 화면"이 오디오 없음/저정보로 INCONCLUSIVE일 때 비주얼만으로 정렬될 수 있음 — Stage 10/11 비주얼 검증 + Stage 13 REVIEW 라인으로 방어(기존 Ruling), 스펙 위반 여부는 next3 §342 기준 재확인 필요 |
| (b) Stage 8 piecewise 오디오 정렬 | 세그먼트별 오프셋 검색 — 복잡도 높음, N4-04 범위 | 비용·정확도 실측 필요 |
| (c) 관측 불가 인정 | 중간 삽입은 Unknown 유지 — 테스트를 관측 불가로 기록 | next4 §3이 "중간 광고 제거" 테스트를 명시 — 미달 사유로 기록 필요 |

next4 §2 승인 범위 판단: (a)는 "UniqueObserved | 검증 단계 추가 허용"과 N4-04 "오디오 Unknown으로
남기고 영상 후보와 별도 보고" 방향과 일치 — Stage 9 처리 범위 확장이므로 구현 전 사용자 확인 권장.

## 미완료·재개 위치

1. **(a) Stage 9 확장 구현** — SpanAligner VerifiedPairs에 CROSS_INCONCLUSIVE 포함(오디오 Unknown 표기),
   이후 DiscrepancyVerifier가 중간 삽입을 관측하는지 재검증. 구현 전 사용자 확인 권장(안전 영향).
2. 구간 분리·길이 제약 테스트 — 중간 삽입 해소 후 재실행.
3. TimelineViewModel UNIQUE_OBSERVED 표기 추가("고유 확인(비교 대상 기준)" — next4 §89).
4. 회귀 + AUDIT-004 갱신 + N4-03 완료 처리.

## 핵심 학습(디버깅 단서)

- concat 필터 입력 순서는 segment별 인터리브([v0][a0][v1][a1]) — [v0][v1][a0][a1]는 media type
  mismatch(실측 exit -22).
- A측 고유 관측은 동작 확인(앞 추가 테스트 — A 선행 5초 고유 관측 통과). B축 잘못된 복제(대응 구간이
  아닌 시간축 복사) 수정 완료 — 방향별 소유 기록으로 정정.

## 다음 세션 첫 명령

```
dotnet test tests\Unit --filter "FullyQualifiedName~N403DiscrepancyTests" --logger "console;verbosity=detailed"
```
(진단 출력 복원된 상태 — EDGES 출력으로 상태 재확인 후 (a) 구현)
