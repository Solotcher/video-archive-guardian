# 복구 가이드 (Recovery Docs — PRD §14.3·14.4, T080)

저널 기반 복구 절차. **fail closed 원칙**: 판단이 서지 않으면 파일을 조작하지 않고 보존한다.

## 1. 저널이 단일 진실 원천

- 모든 격리 작업은 `operations` + `quarantine` 테이블에 **저널이 파일 작업보다 먼저 기록**됩니다(synchronous=FULL).
- 저널에는 op_id, 원본 경로, 격리 경로, 예상 SHA-256, 진행 단계(phase)가 기록됩니다.
- DB 파일 자체의 단순 복사는 활성 WAL 상태에서 금지 — 백업은 online backup API(`Database.BackupTo`)만 사용합니다.

## 2. 장애 후 상태 조정

`Recovery.ReconcileAll()`을 실행하면 미완료 operation을 저널과 실제 파일 위치로 대조해 판정합니다:

| 발견 상태 | 판정 | 의미 |
|---|---|---|
| source+dest 둘 다 | **RECOVERY_REQUIRED** — 양쪽 보존 | 자동 재삭제 없음(INV-06). 사용자가 확인 후 처리 |
| dest만 + 해시 일치 | COMMITTED 확정 | 이동 완료 — 저널 대조 통과 |
| source만 | RENAME_INTENT 정규화 | rename 미수행 — 재시도 가능 |
| 둘 다 없음 | **CRITICAL** | 원본 손실 의심 — 모든 관련 작업 중지, 수동 조사 |
| 어느 쪽이든 해시 불일치 | RECOVERY_REQUIRED | fail closed — 복구 전 수동 확인 |

## 3. 격리 복구(Restore)

1. `quarantine` 테이블에서 대상의 quarantine_id·source_path·sha256·state 확인(COMMITTED만 복구 가능).
2. `Recovery.Restore(quarantineId)` 실행 — 복구 전 해시 검증, 원래 경로 점유 시 **덮어쓰지 않고** `-restored-<id>` 이름으로 복구.
3. state가 RESTORED로 갱신되고 restored_path가 기록됩니다.

## 4. 저널만으로 위치 복구 (PRD §14.4)

DB만 남고 파일 위치를 알아야 할 때:

```sql
SELECT op_id, source_path, dest_path, expected_hash, phase FROM operations ORDER BY rowid;
SELECT quarantine_id, source_path, dest_path, state, restored_path FROM quarantine;
```

- COMMITTED: 파일은 dest_path에 있음.
- RESTORED: 파일은 restored_path에 있음.
- RECOVERY_REQUIRED/CRITICAL: 양쪽 경로를 수동 확인 — 자동 조치 없음.

## 5. 금지 사항

- 미완료 op의 파일을 임의로 삭제·이동하지 않습니다(저널 소유 재개만 허용).
- CRITICAL 상태를 자동으로 재삭제하지 않습니다.
- 이 문서는 엔지니어링 안내이며 법률 자문을 대체하지 않습니다.
