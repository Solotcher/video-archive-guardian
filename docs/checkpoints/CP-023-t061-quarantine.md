# 체크포인트 CP-023: T061 Quarantine/Restore/ComparePreview 완료 (TDD)

- 일시: 2026-12-16 (KST)
- 방법: **TDD — sequential-thinking MCP 설계(3단계) → RED(10/10 실패) → GREEN → 143/143**
- 상태: T061 완료 — PRD §20.2 검증 조건(approval and end-to-end) 충족

## 완료 증거

1. `QuarantineViewModel` — 승인 경로 **3중 guard**(INV-04):
   - 미승인 실행 거부 → 원본 유지 확인
   - 승인 계획에 없는 항목 거부
   - 격리 대상이 아닌 항목(Keep) 거부
   - `Approve(plan, confirmedDigest)`: **digest 일치 시에만 승인**(불일치 → false, INV-05 — 표시 계획≠실제 계획 방지), RevokeApproval 철회
   - **end-to-end 실측**: 스캔→계획→승인→격리(COMMITTED, keeper 유지)→**restore(원래 경로 복귀 + dest 소멸)**
2. `ComparePreviewViewModel`: `MapAToB` — 세그먼트 검색 → **B 시각 = A 시각 + OffsetUs**(tB=tA+offset, T050 정의), 범위 밖 null, 다중 세그먼트(trim/split) 올바른 세그먼트 선택
3. **dotnet test 실측: 실패 0 / 성공 143 / 전체 143** (Quarantine 7 + ComparePreview 3 포함)
4. RED 실패 실측 10/10 확인 후 구현
5. 구현 중 발견·수정 2건: MapAToB 부호 오류(−offset → +offset), Approve 거부 방식(throw → bool 반환 — §13 예외 전파 금지 일관성)

## 안전 확인

- **승인 없는 실행 경로 없음** — guard 테스트로 강제(INV-04)
- digest 불일치 승인 불가(INV-05)
- Restore는 안전 방향 작업(격리 승인과 별개) — 해시 검증은 Recovery가 수행
- 테스트는 Temp sandbox만 사용

## 재개 위치

- 다음: **T070** — large corpus benchmark/stress (10k~50k DB·지문, 24h soak, resource cap report — PRD §20.2)
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
