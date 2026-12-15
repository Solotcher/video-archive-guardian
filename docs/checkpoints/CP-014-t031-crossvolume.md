# 체크포인트 CP-014: T031 Cross-volume copy 완료

- 일시: 2026-12-15 (KST)
- 상태: T031 완료 — PRD §20.2 검증 조건(disk full 대용 취소, hash, conflict, restart) 충족
- **MVP 원칙: COMMITTED 후에도 source 유지 — 원본 제거 없음**

## 완료 증거

1. `CrossVolumeCopier`: 저널 상태 머신(PRD §14.3) — PREPARED(저널 선행) → VERIFIED_SOURCE_KEEPERS → COPYING(.partial, `FileMode.CreateNew` exclusive) → FLUSHED(flushToDisk) → DEST_HASH_VERIFIED(.partial 재해시) → DEST_FINALIZED(no replace) → DEST_RECHECKED → **COMMITTED(source 유지)**
2. 실패 처리: 취소·IO 오류(disk full 대용) 시 .partial 유지(임의 삭제 금지) + source 유지 + state=FAILED; 재시도는 새 operation(op_id별 .partial 유니크 — 선점 파일 무손상)
3. `Recovery` 모드 구분: same-volume rename(둘 다 존재=RECOVERY_REQUIRED) vs cross-volume copy(source 유지 정상 — dest 존재·해시가 판정 기준) — quarantine manifest 기반 판별
4. **dotnet test 실측: 실패 0 / 성공 64 / 전체 64** (SafeExecutor 10 + CrossVolume 6 포함)
5. 테스트 커버: source 유지+dest 해시 일치, conflict 시 선점 파일 무손상, 취소 시 .partial 유지+source 유지, restart(COPYING 저널→Committed 확정), 복사 해시 일치
6. 구현 중 발견·수정: Recovery가 cross-volume 모드를 구분하지 못해 정상 상태를 RECOVERY_REQUIRED로 오판 — manifest 기반 모드 판별 추가

## 안전 확인

- Temp sandbox만 사용, 실제 사용자 파일 무접촉
- 모든 실패 시나리오에서 source 유지(원본 손실 0), .partial 임의 삭제 없음

## 재개 위치

- 다음: **T040** — MediaWorker & resource scheduler (bounded pipes, timeout, cancellation — PRD §6 M06)
- 병행 필요: fpcalc v1.6.2 확보
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
