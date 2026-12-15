# 체크포인트 CP-010: T012 Scanner 완료

- 일시: 2026-12-15 (KST)
- 상태: T012 완료 — PRD §20.2 검증 조건(Unicode/offline/junction/hardlink) 전부 충족

## 완료 증거

1. `src/Archive.Application` 신설 (Domain·Storage 참조)
2. `NativeFileId`: `GetFileInformationByHandleEx(FileIdInfo)` P/Invoke — 볼륨 일련번호+128비트 파일 ID (PRD §14.2 FILE_ID_INFO)
3. `Scanner`:
   - RegisterRoot(멱등, volumes+roots upsert, 물리 그룹은 초기 UNRESOLVED — M17 과제)
   - Scan: reparse point 순회 제외(순환 차단), hardlink alias 재연결, 증분((size,mtime) 동일 시 버전 유지), 완료 generation에서만 missing 표시, 루트 오프라인 시 확정 없이 실패 상태(PRD §12.2)
   - FAT 등 ID 획득 실패 시 경로 해시 임시 ID(shortcut 주석 — 강한 해시 보완 후속)
4. **dotnet test 실측: 실패 0 / 성공 34 / 전체 34** (Domain 15 + Storage 11 + Scanner 8)
5. 검증 테스트: 한글·공백 경로 원문 보존, hardlink 2경로→1 files 행(link_count=2), junction 미순회+카운트, mtime 변경→새 version, 오프라인 루트 기존 경로 유지, 스캔 후 파일 해시 불변(읽기 전용), 존재하지 않는 루트 등록 거부
6. 구현 중 발견·수정: paths UNIQUE 제약(volume_id 없음 — normalized_path 단독 unique가 동치), 첫 버전/변경 버전 집계 구분(New/Changed/Unchanged)

## 안전 확인

- 테스트는 Temp 합성 파일만 사용, 실제 사용자 디렉토리 무접촉
- 스캔 후 파일 내용 해시 불변 테스트로 읽기 전용 원칙 확인

## 재개 위치

- 다음: **T020** — ExactHash & exact candidates (equality, mutation, size collision 검증)
- 병행 필요: fpcalc v1.6.2 확보
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
