# CP-042 — RGA-003~008 완료 + P1-010~012 보완 (2026-12-16)

- 테스트: 288/288 (건너뜀 0, 병렬화 비활성화)
- 커밋: 8074762(RGA-003), aa48782(RGA-004/005), 01e1622(RGA-008), dac9905(RGA-006 테스트)

## 완료

- RGA-003: 승인 digest 일원화(GetApprovalDigest = 실행 스냅샷), DRY_RUN 조건부 1행 갱신, 단일 트랜잭션, 재승인 거부
- RGA-004: ux_operations_active_source 부분 고유 인덱스(타 계획 동일 파일 중복 실행 차단), keeper 수 distinct fs_file_id ≥ MinCopies 실측
- RGA-005: plan_items.protected_root/backup_role 기록(마이그레이션), 실행 시 현재 roots 대조 — 불명확·변경 fail closed
- RGA-006: 경계별 시뮬레이션(RENAMED 직후→Committed, VERIFIED_DEST+양쪽→복구 요구 보존, PREPARED·상태확정 사이는 GA-008)
- RGA-008: VerifiedIntervals 합집합 직접 계산(비율 신뢰 금지), Upscale null→Hold(UPSCALE_UNASSESSED), 상충 관계 Conflict 우선

## 미완료(다음 세션)

- RGA-007 실측(교차 볼륨 — 단일 볼륨 한계), P1-010 물리 디스크 매핑·HDD 동시성·녹화 감지 고도화, P1-011 드리프트 분류·불연속 PTS·10만 실측, P1-012 PDQ 검토·10만+ 실측
- P1-013 진입 전 사용자 검토 필수

## 다음

독립 검수 응답 → RGA-007 실측 환경 확보 또는 P1-013(사용자 승인 시) → P1-014~016 → GATE B
