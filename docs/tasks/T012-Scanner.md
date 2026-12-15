# TASK T012: Scanner — roots·inventory·physical volume mapping

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T010(T010~11), T011 (완료). PRD §20.2 T012 — 검증: **Unicode/offline/junction/hardlink**
- 근거: PRD §12.2 증분·재개, §14.2 파일 신원·보호, M02 Scanner, §11.1 볼륨↔물리 디스크 구분

## 목표

루트 등록 → 파일 순회 → files/paths/file_versions 기록까지의 인벤토리 파이프라인을 구현한다. 파일 신원은 **Windows FILE_ID_INFO**(볼륨 일련번호 + 128비트 파일 ID) 기반으로 hardlink alias와 rename 재연결을 지원한다.

## 허용 수정 범위

- `src/Archive.Application/` (신설), `tests/Unit/`, `VAG.sln`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 실제 사용자 디렉토리 스캔 (테스트는 Temp 합성 파일만)
- 쓰기 작업 — 스캔은 읽기 전용 (PRD M02), 파일 내용 수정 금지
- junction/symlink/reparse 통과 (순환 차단)
- 루트 탈출(승인 경로 밖 순회) 금지

## 핵심 동작 명세

1. 파일 ID: `GetFileInformationByHandleEx(FileIdInfo)` — FILE_ID_INFO(볼륨 일련번호 8B + 파일 ID 16B) → fs_file_id hex 문자열. 핸들은 FILE_READ_ATTRIBUTES + FILE_FLAG_BACKUP_SEMANTICS.
2. reparse point(junction·symlink)는 순회에서 **제외**(AttributesToSkip=ReparsePoint) — 건너뛴 수만 카운트.
3. hardlink: fs_file_id 동일 → 동일 files 행, paths에 경로 alias 추가. link_count 기록.
4. 증분: (fs_file_id, size, mtime) 동일 → 기존 file_version 재사용(증분). 변화 시 새 version 생성 후 files.current_version 갱신.
5. 오프라인 루트: 루트가 없으면 **기존 paths를 missing/deleted로 확정하지 않고** 스캔을 실패 상태로 종료(PRD §12.2). scan_generation은 완료 시에만 기록.
6. 물리 볼륨 매핑(최소): volumes에 volume_id(마운트 GUID가 아니면 "serial-" 접두 hex), serial, physical_group(초기 "UNRESOLVED" — M17 과제).

## 검증 조건 (완료 판정)

`dotnet test` 통과:
1. Temp 루트에서 합성 파일 스캔 — files/paths/file_versions 기록, 재스캔에서 신규 0건(증분)
2. **한글·공백 경로** 파일 스캔 및 원문 보존
3. **hardlink 2개** — fs_file_id 동일, paths 2개, link_count 기록
4. **junction 포함 트리** — junction 대상 순회 없음, skipped 카운트
5. **mtime/size 변경** 후 재스캔 — 새 file_version 생성
6. **오프라인 루트** — 기존 paths 유지, 스캔 상태 실패
7. 읽기 전용: 스캔 후 파일 내용 무변화
