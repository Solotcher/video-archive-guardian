# 체크포인트 CP-012: T021 Retention Planner(dry-run) 완료

- 일시: 2026-12-15 (KST)
- 상태: T021 완료 — PRD §20.2 검증 조건(keeper/backup protection, JSON report) 충족

## 완료 증거

1. `RetentionPlanner`: EXACT_BYTES 동치 그룹(BFS, 직접 검증 에지만 — INV-03) → §10.3 게이트 순서 적용
   - 게이트 1: files.current_version 불일치 멤버 제외(HOLD)
   - 게이트 2: protected/backup 루트 격리 금지(INV-07), backup_role keeper 강제
   - 게이트 5: 그룹당 keeper 1개 — 격리 후보끼리 서로의 대체 금지(§10.3.5)
   - 최소 복제: 격리 후 남는 복제 수(members-1) ≥ MinCopies만 격리 허용
   - plans+plan_items 기록(policy_hash, snapshot_digest=items 직렬화 SHA-256, status=DRY_RUN)
2. `DryRunReport.ToJson`: plan_id·status·policy_hash·snapshot_digest·items·드라이런 고지문 포함
3. **dotnet test 실측: 실패 0 / 성공 49 / 전체 49** (Domain 15 + Storage 11 + Scanner 8 + ExactHash 7 + Retention 8)
4. 테스트 커버: protected keeper(일반 2만 격리), protected-only 그룹 격리 0, MinCopies 미달 격리 0(INV-07), MinCopies 충족 시 backup keeper, 구버전 HOLD 제외, digest 재현(INV-05), JSON 파싱, 드라이런 파일 무변화(INV-04)
5. 테스트 보완: ScanAll 헬퍼에 ExactCandidateFinder 단계 추가(스캔→후보→planner 실제 파이프라인 순서)

## 안전 확인

- **파일 작업 전무** — 계획 생성만. 드라이런 후 파일 존재·내용 불변 테스트로 확인 (INV-04)
- protected/backup 루트 격리 금지 테스트 통과 (INV-07)

## 재개 위치

- 다음: **T030** — journal/rename/restore same-volume (crash injection every transition, PRD §14.3)
- 병행 필요: fpcalc v1.6.2 확보
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
