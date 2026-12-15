# TASK T030: SafeExecutor — journal/rename/restore (same-volume)

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T021 (완료). PRD §20.2 T030 — 검증: **fault injection 전 단계, overwrite 0, 원본 손실 0, keeper lock**
- 근거: PRD §14.3 저널 상태 머신(PREPARED→VERIFIED_SOURCE_KEEPERS→RENAME_INTENT→RENAMED→VERIFIED_DEST→COMMITTED), §14.4 복구, INV-06(실패=보존 우선), M14 SafeExecutor, M15 Recovery
- **범위 제한: 격리 동작 검증은 테스트 전용 Temp sandbox에서만 수행한다.**

## 목표

승인된 계획 항목(EXACT_MATCH 격리 후보)을 저널 상태 머신으로 안전하게 격리하고, 장애 후 복구 조정과 복구를 구현한다.

## 허용 수정 범위

- `src/Archive.Application/`(SafeExecutor·Recovery), `tests/Unit/`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- overwrite(덮어쓰기) 전부 금지 — dest 충돌은 UUID 경로 또는 실패
- 실패 시 자동 재시도·자동 삭제 금지 (INV-06: 실패는 보존 우선, 의심스러우면 양쪽 유지)
- cross-volume 이동 금지 (T031 범위), 영구 삭제 금지
- 실제 사용자 파일 접근 금지 (테스트는 Temp sandbox만)

## 핵심 동작 명세 (PRD §14.3)

1. `SafeExecutor.ExecuteQuarantine(plan, item, quarantineRoot)`:
   - PREPARED: operations+quarantine 저널을 먼저 기록(durable manifest: op_id, source/dest, expected sha256·size) — **저널이 파일 작업보다 앞선다**
   - VERIFIED_SOURCE_KEEPERS: source 존재+해시 재검증, keeper 경로 존재 확인(keeper lock)
   - RENAME_INTENT → File.Move(overwrite: false) → RENAMED
   - VERIFIED_DEST: dest 해시 재검증 → COMMITTED
   - 실패 시: quarantine state=FAILED + error 기록, **현재 phase 유지**(Recovery가 판정), source·dest 보존
2. `Recovery.ReconcileAll()`: 미완료 operation 상태 판정
   - source+dest 둘 다 → RECOVERY_REQUIRED (양쪽 보존 — INV-06)
   - dest만 + 해시 일치 → 저널 대조 후 이동 완료 확정(COMMITTED)
   - source만 → RENAME_INTENT로 정규화(재시도 가능)
   - 둘 다 없음 → RECOVERY_REQUIRED(critical)
   - 해시 불일치 → RECOVERY_REQUIRED
3. `Recovery.Restore(quarantineId)`: dest→원래 경로, 경로 충돌 시 다른 이름(overwrite 금지), state=RESTORED
4. phase는 실제 완료 단계만 기록 — 크래시 시뮬레이션은 저널 phase 조작으로 검증

## 검증 조건 (완료 판정)

`dotnet test` 통과:
1. 정상 격리: source 소멸, dest에 동일 내용, COMMITTED, keeper 유지
2. **overwrite 0**: dest 자리 선점 → 예외, dest 내용 보존, source 유지
3. **원본 손실 0**: 모든 실패 시나리오에서 source 또는 dest에 데이터 존재
4. **keeper lock**: keeper 소실 시 실행 거부
5. crash injection: PREPARED(미이동)→reconcile→재시도 가능, RENAMED(파일 이동됨)→reconcile→COMMITTED, 둘 다 존재→RECOVERY_REQUIRED 양쪽 보존, 둘 다 없음→RECOVERY_REQUIRED
6. restore: 복구 후 원래 경로 복귀 + dest 소멸; 충돌 시 다른 이름 복구
