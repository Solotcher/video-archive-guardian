# TASK T011: SQLite schema·jobs·backup/migrations

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T010 (완료). PRD §20.2 T011 — 검증 조건: **kill/resume/idempotency tests**
- 근거: PRD §12 데이터베이스 및 증분 분석, §12.1 논리 스키마, §12.2 증분·재개, ADR-0004

## 목표

Archive.Storage 프로젝트로 PRD §12.1 논리 스키마를 구현하고, JobStore(jobs)의 lease·idempotency·resume을 단위 테스트로 검증한다.

## 허용 수정 범위

- `src/Archive.Storage/`, `tests/Unit/`(Storage 테스트), `VAG.sln`, `third_party/DEPENDENCIES.md`(Microsoft.Data.Sqlite 버전), 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 파일시스템·실제 미디어 접근 (DB 테스트는 임시 파일만 사용 — Temp)
- 스키마를 편의로 축소하는 것 (Unknown/protected/backup 정책 컬럼 등 안전 필드 삭제 금지)
- 임의 최신 버전 추종 — 패키지 버전 고정 후 기록

## 범위 (최소 완성 단위)

1. 스키마 DDL: PRD §12.1 전체 19개 테이블 + 명시 인덱스 (FTS5 paths 검색은 후속)
2. `Database.Initialize`: 외래 키 ON, WAL, busy_timeout, safe journal용 synchronous=FULL, schema_version 마이그레이션 체계
3. `JobStore`: enqueue(idempotency_key unique 위반 거부), lease 획득/만료, checkpoint 갱신, 상태 전이(QUEUED→RUNNING→SUCCEEDED/FAILED), STALE 판정
4. Backup: Microsoft.Data.Sqlite의 online backup API 경로 + 호출 테스트 (활성 WAL 파일 복사 금지 원칙 반영)

## 검증 조건 (완료 판정)

1. `dotnet test` — 아래 테스트 전부 통과:
   - 스키마 생성 2회 실행(멱등) 성공
   - 외래 키 위반 거부
   - WAL 모드 + synchronous=FULL 설정 확인
   - 동일 idempotency_key 재enqueue 거부 (idempotency)
   - lease 획득 후 만료 시각 지나면 다른 worker가 STALE 판정 (resume)
   - checkpoint 갱신 후 재조회 일치 (resume)
   - backup 파일 복원 후 jobs 조회 일치
2. 커밋: 테스트 통과 후 (실측 출력 기록)
