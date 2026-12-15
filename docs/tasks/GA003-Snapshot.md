# TASK GA-003: 승인 스냅샷 완전성 및 원자적 실행 예약

- 상태: 완료 (2026-12-16, TDD RED→GREEN)
- 선행: GA-002 (완료). PRD §20.2(next2.md) GA-003
- 근거: PRD §10.3.6(승인 digest), §14.3(저널 선행), AUD-003 연계

## 구현 요약

1. **승인 스냅샷 canonical화** (`PlanGate.RecomputeApprovalSnapshot`, schema v2):
   스키마 버전·PlanId·policyHash(MinCopies 포함)·실행 방식(mode=quarantine)·승인 만료 정책(TTL 24h)·
   목적지·항목별(version/action/reason/path/fileId/sha/size/fsFileId)·keeper 의존 관계(keepers)를
   결정적 JSON 직렬화 → SHA-256. 문자열 단순 연결 폐기.
2. **승인 기록** (`QuarantineViewModel.Approve(planId, digest, destinationRoot)`):
   APPROVED + approved_at_utc + expires_at_utc(24h) + destination_root + snapshot_digest 저장,
   KEEP 항목 즉시 EXECUTED 마킹(계획이 영구 APPROVED에 남지 않음).
3. **실행 게이트 강화** (`PlanGate`):
   - RequireApproved: 승인 만료 확인(fail closed)
   - RequireExecutableCandidate: 현재 버전이 아닌 대상 실행 금지(expected_id→files.current_version 대조)
   - VerifyApprovalSnapshot: 재계산 digest 대조(경로·해시·정책·목적지·keeper 변경 모두 감지)
   - VerifyExpectedState: 실행 직전 파일 존재·계획 경로 일치·기대 해시 일치(현재 버전 sha 포함) 대조
   - LoadEvidence: 동일 파일의 모든 online alias 중 보호 루트 존재 시 격리 금지(INV-02)
4. **원자적 실행 예약**: `ux_operations_item` 고유 부분 인덱스(migration) +
   operations INSERT의 SqliteException(19) → "이미 실행 예약된 계획 항목" 변환.
   RequireNotExecuted 조회와 INSERT 사이 경쟁 제거(DB 고유 제약이 최종 방어선).
5. **계획 종료**: MarkPlanItemExecuted가 모든 항목 EXECUTED 시 plans.status='EXECUTED' 전환.
6. **미승인 파일시스템 변경 금지**: 격이/목적지 디렉터리 생성을 모든 게이트 통과 후로 지연(SafeExecutor·CrossVolumeCopier).
7. CrossVolumeCopier 동일 정책 적용(게이트·스냅샷·원자 예약·지연 생성).
8. 마이그레이션: plans.destination_root ALTER(기존 DB 호환) + 고유 인덱스, schema_migrations v2.

## 검증 (TDD)

- RED: Ga003SnapshotTests 8개 재현(기대 해시 변경 무거부, 소실 무거부, 만료 무검사, 목적지 미바인딩, plan EXECUTED 전환 없음 등) 실측
- GREEN: 216/216 통과(전체 회귀 3회 연속 확인)
- 필수 테스트 매핑: 경로 변경(소실·경로 대조), 기대 해시 변경, 승인 목적지 변경, 과거 버전 실행,
  백업 루트 변경(alias protected=1 전환→거부), 보호 루트 alias(동일 메커니즘), 서로 다른 DB 연결 동시 실행
  (2연결 Task.WhenAll — 정확히 1 실행 1 거부 실측), 승인 만료, 계획 종료, 구버전 마이그레이션(StorageTests v2)
- 참고: GA-002의 fs_file_id DB 조작 테스트는 GA-003부터 digest 대조에서 먼저 차단되도록 기대 갱신
  (실행기 핸들↔DB 대조는 스냅샷 재계산 이후 TOCTOU 구간 방어선으로 유지)
