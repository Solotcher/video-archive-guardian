# TASK GA-002: 파일 잠금 수명 및 실제 신원 기반 TOCTOU 방어

- 상태: 진행 중 (2026-12-16 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: GA-001 (완료). PRD §20.2(next2.md) GA-002 — 검증: 검증↔COMMITTED 구간 keeper 보호, 파일 신원 대조, 경쟁 조건 차단
- 근거: PRD §14.2(처리 직전 신원 재확인·공유 모드), AUD-001 연계

## 목표

keeper 잠금을 **작업 완료/실패까지 유지**하고(쓰기+삭제+rename 차단), 후보·keeper의 **열린 핸들 FILE_ID_INFO 신원**을 DB 기록과 대조하며, rename 후 목적지가 검증한 파일 객체임을 신원+해시 이중으로 확인한다.

## 허용 수정 범위

- `src/Archive.Application/ExactHasher.cs`(OpenKeeperLockedRead), `src/Archive.Application/NativeFileId.cs`(GetIdFromHandle), `SafeExecutor.cs`, `CrossVolumeCopier.cs`, `tests/Unit/Ga002LockTests.cs`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- keeper 검증 후 잠금 조기 반납 금지 (핸들은 finally에서 해제)
- 원본 핸들 재해시만으로 목적지 검증 대체 금지 — dest 경로 신원+해시 이중 검증
- 실제 방송 자료 접근 금지 (Temp만)

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. `ExactHasher.OpenKeeperLockedRead`: FileShare.Read — 쓰기·삭제·rename 모두 차단. 잠금 실패는 IOException → fail closed
2. `NativeFileId.GetIdFromHandle(SafeFileHandle)`: 열린 핸들의 (volumeSerial, fileId) 조회
3. `BuildFsFileId(volumeSerial, low, high)` 헬퍼 — Scanner·신원 대조 공용 형식
4. SafeExecutor.RunPhases: keeper 핸들을 List에 수집(finally 해제), keeper·후보 fs_file_id DB 대조, rename 후 **dest 경로 신원 대조 + dest 실해시 재검증** 이중 확인
5. CrossVolumeCopier: keeper 동일 적용

## 검증 조건 (완료 판정, TDD)

RED(6/6 실패)→GREEN:
1. keeper 잠금은 쓰기와 삭제를 모두 차단한다(Windows 공유 위반 실측)
2. keeper 잠금은 rename도 차단한다
3. 후보 fs_file_id DB 불일치 → 거부
4. keeper fs_file_id DB 불일치 → 거부
5. 정상 격이 후 dest 파일 객체 신원 == 원본 핸들 신원(파일 객체 추적 실측)
6. 기존 정상 경로 회귀 없음
