# 체크포인트 CP-020: T052 Quality/Upscale 판정 완료 (TDD)

- 일시: 2026-12-15 (KST)
- 방법: **TDD — sequential-thinking MCP 설계(3단계) → RED(9/9 실패, 1개는 INV 방어 회귀 테스트로 즉시 통과 정상) → GREEN → 116/116**
- 상태: T052 완료 — PRD §20.2 검증 조건(known reference ranking, unknown cases) 충족

## 완료 증거

1. `QualityComparator.Compare`: **Pareto 규칙**(PRD §9.3) — Superior 조건 = betterA>0 && betterB==0 && worseA==0(margin 초과 기준); 트레이드오프 → ParetoEqual(강제 REVIEW 근거); margin 미달 → Tie
2. `UpscaleAssessor.Assess`: **방어적 3구간** — H_norm < L_norm×(1−margin) → Suspected; H_norm ≥ L_norm → PlausibleNative; **낮은 방향 margin 이내 → Unknown**(provenance 없이 판정 불가)
3. **INV 방어 테스트**: `ConfirmedOriginal`이 enum에 없음을 검증(확정 원본 표기 금지 — PRD §9.2.4)
4. VMAF 절대 우위 해석 금지 테스트: VMAF 우위 + 비트레이트 열위 → 트레이드오프(ParetoEqual) — Superior 불가
5. **dotnet test 실측: 실패 0 / 성공 116 / 전체 116** (Quality 6 + Upscale 4 포함)
6. 구현 중 발견·수정: 업스케일 "동등" 판정이 낮은 방향까지 PlausibleNative로 만드는 문제 → 방어적 3구간(낮은 방향 margin 이내 = Unknown)으로 재설계; 비트레이트 차원 방향 오류(테스트 의도 정리)

## 안전 확인

- 본 판정을 자동 보존 결정에 사용하지 않음 — 근거 표시만 (PRD §9.3 초기 방침)
- 실측 기입(ffmpeg laplacian/blockdetect/VMAF 파이프) 미포함 — 판정 로직만, 통합은 후속

## 재개 위치

- 다음: **T053** — multi-file planner/review (direct proof, conflicts, no cascading removal — PRD §10.3 전체 게이트·M13 확장)
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
