# TASK T031: cross-volume verified copy (원본 제거 없음)

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T030 (완료). PRD §20.2 T031 — 검증: **disk full, hash, conflict, restart**
- 근거: PRD §14.3 다른 볼륨 상태 머신(PREPARED→VERIFIED_SOURCE_KEEPERS→COPYING(dest .partial, exclusive)→FLUSHED→DEST_HASH_VERIFIED→DEST_FINALIZED(no replace)→DEST_RECHECKED→COMMITTED), §14.3 원칙(실패 시 source 유지, .partial 임의 덮어쓰기·삭제 금지), **MVP는 원래 경로 제거 금지**

## 목표

다른 볼륨으로의 검증 복사: 저널 선행 → .partial exclusive 복사 → flush → 재해시 검증 → 최종 이름 확정 → COMMITTED. **COMMITTED 후에도 원본(source)은 유지된다.**

## 허용 수정 범위

- `src/Archive.Application/CrossVolumeCopier.cs` (신설), `tests/Unit/`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- **source 제거 금지** (PRD: MVP는 원래 경로 제거 미지원 — 이후 별도 승인 기능)
- .partial 임의 덮어쓰기·삭제 금지 (저널 소유 재개만 허용)
- 동일 볼륨 격리와 혼용 금지 — copier는 copy 전용(같은 볼륨이라도 동작 동일, 볼륨 구분 검사는 상용 단계)

## 핵심 동작 명세

1. PREPARED 저널 선행(operations+quarantine, expected sha256)
2. VERIFIED_SOURCE_KEEPERS: source 존재+해시, keeper 존재
3. COPYING: `FileMode.CreateNew`로 `<dest>.partial` exclusive 생성, 스트림 복사(cancellation 지원)
4. FLUSHED: Flush(flushToDisk: true)
5. DEST_HASH_VERIFIED: .partial 재읽기 SHA-256 비교
6. DEST_FINALIZED: File.Move(.partial→최종, overwrite:false) — 최종 경로 선점 시 실패
7. DEST_RECHECKED: 최종 파일 해시 재확인
8. COMMITTED: quarantine state=COMMITTED, **source 유지**
9. 실패(취소·IO 오류·disk full): .partial 유지 + state=FAILED + source 유지; 저널 phase는 실제 완료 단계 유지

## 검증 조건 (완료 판정)

`dotnet test` 통과:
1. 정상 복사: dest 파일 내용==source(해시), COMMITTED, **source 존재 유지**
2. conflict: 최종 경로 선점 → 실패, 선점 파일 무손상, source 유지
3. 취소(=disk full 등 IO 중단 대용): 복사 중단 시 .partial 유지(임의 삭제 금지), source 유지, state=FAILED
4. restart: COPYING 단계 저널만 남은 상태 → reconcile이 재시도 가능(PENDING)으로 판정
5. 해시: 복사 후 dest 해시==source 수동 SHA-256
6. Temp sandbox만 사용
