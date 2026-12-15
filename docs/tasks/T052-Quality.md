# TASK T052: quality metrics / upscale suspicion

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: T051 (완료). PRD §20.2 T052 — 검증: **known reference ranking, unknown cases**
- 근거: PRD §9.1(대리 지표는 절대 우위 아님), §9.2(업스케일 방어 — 실효 크기 정규화 비교, provenance 없이 확정 원본 표기 금지), §9.3(Pareto — no-worse + 1차원 우수 + margin), §10.1(누락 모달은 미측정), M12

## 목표

품질 지문(차원별 측정값)이 주어졌을 때 Pareto 우위를 판정하고, 업스케일 의심을 분류한다. **자동 보존 결정에 이 판정을 쓰지 않는다**(PRD §9.3 "초기에는 통합 점수로 자동 처리하지 않는다").

## 허용 수정 범위

- `src/Archive.Application/QualityMetrics.cs`, `tests/Unit/QualityMetricsTests.cs`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 실측 기입(ffmpeg laplacian/blockdetect/VMAF 파이프) 포함 금지 — 판정 로직만 (통합은 후속)
- '확정 원본(ConfirmedOriginal)' 판정 추가 금지 — provenance 없이 불가 (PRD §9.2.4)
- 참조 품질(VMAF) 점수를 절대 우위로 해석하는 로직 금지 (PRD §9.1)

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. `QualityMetric(Name, ValueA, ValueB, HigherIsBetter, RelativeMargin)` — 미측정 차원은 목록에서 제외(호출자 책임), UnknownDimensions로 카운트
2. `QualityComparator.Compare(metrics)` → Superior(A/B)/ParetoEqual/Tie:
   - Superior(A) = betterA>0 && betterB==0 && worseA==0 (margin 초과 기준)
   - 트레이드오프(betterA>0 && betterB>0) → ParetoEqual — 강제 REVIEW 근거
3. `UpscaleAssessor.Assess(normalizedDetailLow, normalizedDetailHigh, margin=0.10)` → PlausibleNative/Suspected/Unknown — **ConfirmedOriginal 없음**
4. VMAF 점수는 higherIsBetter=true 단일 차원으로만 입력 가능(절대 우위 해석 금지 — Pareto에서 다른 차원과 동등하게만 기여)

## 검증 조건 (완료 판정, TDD)

RED(9/9 실패)→GREEN:
1. 전 차원 우위+margin 초과 → Superior(A)
2. margin 미달 → Tie
3. 트레이드오프 → ParetoEqual
4. 미측정 차원 제외·카운트(유일한 우위 차원이 unknown이면 Superior 아님)
5. 업스케일 의심(H 정규화 디테일 현저 낮음)
6. plausible native(H ≥ L)
7. 경계 애매 → Unknown
8. ConfirmedOriginal 없음 — INV 방어
9. blockiness(낮을수록 좋음) 방향 검증
