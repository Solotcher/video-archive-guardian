# 체크포인트 CP-009: T011 SQLite Storage 완료

- 일시: 2026-12-15 (KST)
- 승인: 사용자가 "T011 SQLite schema 착수" 선택 (= Phase 1 착수 승인)

## 완료 증거

1. `src/Archive.Storage` (net10.0, **Microsoft.Data.Sqlite 11.0.1 고정**)
2. PRD §12.1 스키마 전체: volumes, roots, files, paths, file_versions, media_streams, fingerprints, candidate_edges, match_spans, coverage, quality, review_groups(+members), plans, plan_items, plan_dependencies, jobs, operations, quarantine, events, settings + 명시 인덱스 8개
3. `Database.Open`: foreign_keys=ON, journal_mode=WAL, **synchronous=FULL**(safe journal), busy_timeout=5000, schema_version 마이그레이션(멱등), online backup API 래핑
4. `JobStore`: enqueue(idempotency_key 중복 거부), TryAcquireLease(lease 만료 재획득 = resume), UpdateCheckpoint, Complete/Fail
5. **dotnet test 실측: 실패 0 / 성공 26 / 전체 26** (Domain 15 + Storage 11) — idempotency·lease resume·checkpoint·backup 복원·FK 거부 테스트 포함
6. 테스트 오류 1건 실측 수정: PRAGMA synchronous는 Int64 반환 → Pragma() 문자열 변환

## 안전 확인

- DB 파일은 Temp만 사용, 실제 사용자 파일 무접촉
- safe journal(synchronous=FULL)로 PRD §12 요구 반영 — 활성 WAL 단순 복사 금지 원칙(online backup API만 사용) 테스트로 확인

## 재개 위치

- 다음: **T012** — Scanner/roots/physical volume mapping (PRD §20.2: Unicode/offline/junction/hardlink)
- 병행 필요: fpcalc v1.6.2 확보
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
