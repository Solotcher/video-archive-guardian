# 체크포인트 CP-017: T042 CandidateIndex 완료 (TDD)

- 일시: 2026-12-15 (KST)
- 방법: **TDD — sequential-thinking MCP 설계 추론(5단계) → RED(stub+테스트 6개, 6/6 실패 확인) → GREEN(구현, 전부 통과)**
- 상태: T042 완료 — PRD §20.2 검증 조건(recall vs brute baseline, bounded memory) 충족

## 완료 증거

1. `CandidateIndex` (밴드 LSH 역색인):
   - 64비트 → bands×width 분할(기본 8밴드×8비트), 밴드 키 → posting list(version, frameIndex, hash)
   - `FindCandidates`: 밴드 키 일치 posting만 실해밍 비교(전체 pairwise 금지), 버전별 최소 해밍 → top-K(오름차순)
   - **hot key/overflow**: 밴드당 posting 상한(4096) 초과 시 overflow 마킹 — 관여 결과는 overflow=true(미정보 표시, 고유 판정 근거 금지 — PRD §7.3), posting은 유지
   - 증분 AddFrame, 파라미터 설정 가능(bands×width=64 제약)
2. **dotnet test 실측: 실패 0 / 성공 91 / 전체 91** (CandidateIndex 6 포함)
3. brute-force baseline 대비 recall 실측(100 버전×10프레임 + 인접 변형 10개, T=12): **recall ≥ 0.6 통과** — 8밴드×8비트 이론 기대(≈0.85) 대비 보수적 하한으로 flaky 방지. LSH 특성상 완전 보장 없음(PRD §7.3) — recall은 지속 측정 대상
4. RED 실패 실측: stub 6/6 실패(NotImplementedException) 확인 후 구현 — TDD 사이클 준수

## 안전 확인

- 전체 pairwise 비교 없음 — 밴드 키 일치 posting만 비교
- overflow 관여 결과가 '고유 판정'으로 흐르지 않음(플래그 분리)

## 재개 위치

- 다음: **T050** — temporal alignment/piecewise (offset 투표→RANSAC→piecewise 구간, trim/split/repeat/drift fixtures)
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
