# TASK GA-008: 복구 저널 및 실제 크래시 복구 완성

- 상태: 완료 (2026-12-16, TDD RED→GREEN)
- 선행: GA-007 (완료). PRD §20.2(next2.md) GA-008, AUD-009 연계

## 구현 요약 (`Recovery.cs` + `operations.related_op_id` 마이그레이션)

1. **최종 목적지 확정 후 저널 작성**: 원본 경로 충돌 시 `-restored-N` 이름까지 확정한 뒤 저널 기록
   (저널 dest_path == 실제 복구 경로 보장).
2. **원본 op 명시 연결**: `operations.related_op_id` 컬럼(마이그레이션)으로 복구 op ↔ 격이 op 연결.
3. **복구 전 검증**: 격이 파일 존재 + sha256 대조(기존) + 파일 신원(fs_file_id)을 저널 expected_id에 기록.
4. **안전한 이동/검증 복사**: 동일 볼륨(존재하는 디렉터리 기준 판별)은 File.Move, 교차 볼륨은
   .partial 복사 → 해시 검증 → rename → 원본 삭제(일반 File.Move 의존 금지).
5. **복구 후 해시 재검증**: 최종 목적지 sha256 재검증 실패 시 RECOVERY_REQUIRED(fail closed).
6. **동일 트랜잭션 상태 확정**: operations(원본+복구 op phase=RESTORED) + quarantine(RESTORED, restored_path)
   를 하나의 트랜잭션으로 확정.
7. **원자적 예약**: `UPDATE quarantine SET state='RESTORING' WHERE state='COMMITTED'` 조건부 갱신 —
   동시 복구 경쟁 제거(실측: 이동 정확히 1회, 중복 실행 시 -restored- 사본 없음, 재진입은 멱등).
8. **종류별 상태 머신**: 복구 저널은 RESTORE_PREPARED → RESTORE_VERIFY → RESTORED/RESTORE_ABORTED/
   RESTORE_FAILED, 격이 저널과 분리. PendingOperations는 RESTORED·RESTORE_* 제외(정상 종료 재처리 금지).
9. **RESTORED 재호출**: 존재 + 기대 해시 + 기대 신원(저널 fs_file_id — rename 경로만 기록) 확인.
10. **불일치 자동 발견**: op phase=RESTORED인데 quarantine 상태가 다르면 자동 수정(restored_path 복원),
    저널 없는 고아 예약(RESTORING)은 해제.
11. **크래시 재개**: ReconcileAll이 RESTORE_PREPARED/VERIFY + RESTORING을 판정 — 대상 존재·해시 일치 →
    완료 정규화, 격이 원본 존재 → 예약 해제(재복구 가능), 둘 다 소실 → RECOVERY_REQUIRED.
12. **교차 볼륨 source만 존재**: "양쪽 소실" 오판 제거 — 재시도 가능(Retryable) 판정.

## 검증 (TDD)

RED 6/7(교차볼륨 판정은 우연 통과 — 구현 후 정확히 검증)→GREEN:
저널 순서·연결, RESTORED 재호출 해시·신원 확인, RESTORED 재처리 금지, 동시 실행 이동 1회,
RESTORE_PREPARED 크래시 재개(예약 해제→재복구), COMMITTED↔quarantine 불일치 자동 발견,
교차볼륨 source-only 재시도 판정. 테스트 248/248(3회 연속).

구현 중 발견·수정: 볼륨 판별을 존재하지 않는 대상 경로로 수행하면 실패 → 복사 경로 오발동 →
파일 ID 변경 → 신원 재검증 실패. 디렉터리 기준 판별로 수정(rename은 파일 객체·ID 보존 실측).

## 잔여 (문서화)

- 실제 프로세스 강제 종료(Kill) 테스트는 상태 조작 시뮬레이션으로 대체(하네스 한계) — fault-injection 확장 과제.
- 교차 볼륨 복구 복사 경로와 오프라인 볼륨 구분은 단일 볼륨 테스트 환경 한계로 코드 경로 커버만 실측.
