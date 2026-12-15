# TASK T061: quarantine UI/restore + compare preview

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: T030, T060 (완료). PRD §20.2 T061 — 검증: **approval and end-to-end**
- 근거: PRD §13 Quarantine 화면, §10.3.6(승인 digest), §14.4(복구), INV-04(승인 없이 실행 불가)·INV-05(digest 불일치 무효), T030 SafeExecutor 연계

## 목표

승인 경로를 가진 격리 ViewModel과 A↔B 시간 매핑 compare preview를 구현한다. **승인 없이는 격리가 실행되지 않는다**를 테스트로 강제한다.

## 허용 수정 범위

- `src/Archive.Desktop/ViewModels/ViewModels.cs`(QuarantineViewModel·ComparePreviewViewModel 추가), `tests/Unit/`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 승인 없는 실행 경로 존재 금지 (INV-04 — guard 테스트로 강제)
- digest 불일치 승인 통과 금지 (INV-05)
- 실제 사용자 파일 접근 금지 (테스트는 Temp sandbox만)
- 격리 이외의 작업(삭제·이동) UI 추가 금지

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. `QuarantineViewModel`:
   - `Approve(plan, confirmedDigest)`: confirmedDigest == plan.SnapshotDigest일 때만 승인(불일치 거부 — INV-05)
   - `ExecuteAsync(item, quarantineRoot, executor)`: 3중 guard — 미승인 거부(INV-04), 승인 계획에 없는 항목 거부, 격리 대상이 아닌 항목 거부 → SafeExecutor 실행
   - `RevokeApproval()`: 승인 철회(계획 변경 시)
   - `RestoreAsync(quarantineId, recovery)`: 격리 복구(안전 방향 작업 — 격리 승인과 별개)
2. `ComparePreviewViewModel`: SetSegments(T050 출력) → `MapAToB(aTimeUs)`: 속한 세그먼트 검색 → B 시각(= aTime − OffsetUs), 범위 밖 null

## 검증 조건 (완료 판정, TDD)

RED(10/10 실패)→GREEN(end-to-end 2케이스 포함):
1. 미승인 실행 거부(INV-04)
2. digest 일치 승인 → IsApproved
3. digest 불일치 거부(INV-05)
4. 승인 후 end-to-end: 스캔→계획→승인→격리(COMMITTED, Temp sandbox)
5. Revoke 후 실행 거부
6. 격리 대상 아닌 항목(Keep) 거부
7. restore end-to-end: 원래 경로 복귀 + dest 소멸
8. MapAToB 정상 매핑
9. 범위 밖 null
10. 다중 세그먼트 중 올바른 세그먼트 선택
