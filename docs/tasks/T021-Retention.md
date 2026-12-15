# TASK T021: retention policy / dry-run exact

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T020 (완료). PRD §20.2 T021 — 검증: **keeper/backup protection, JSON report**
- 근거: PRD §10.2 처리 분류(EXACT_ELIGIBLE만 자동 격리 후보), §10.3 보존 정책 게이트, §14.2, INV-03(직접 검증)·INV-04(드라이런 기본)·INV-07(백업 보존), M13 RetentionPlanner

## 목표

EXACT_BYTES 증거만으로 격리 후보 계획을 생성하는 **드라이런 전용** planner를 구현한다. 실행(파일 작업)은 없으며 계획 생성·보호 적용·JSON 보고서가 범위다.

## 허용 수정 범위

- `src/Archive.Application/`(RetentionPlanner·DryRunReport), `tests/Unit/`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- **파일 작업 실행 금지** (격리/이동/삭제 전부 — T030 SafeExecutor 범위)
- protected/backup 루트 파일의 격리 후보화 금지 (INV-07)
- 그룹 소속만으로 격리 근거화 금지 (INV-03 — EXACT_BYTES 직접 증거만)
- 자동 실행 옵션 추가 금지 (드라이런만)

## 핵심 동작 명세 (§10.3 게이트 순서 반영)

1. candidate_edges의 EXACT_BYTES로 동치 그룹 구성(BFS — 직접 검증 에지만 사용, 추이적 새 증거 생성 아님: 동치 그룹의 각 쌍은 체인 edge로 직접 검증됨)
2. 게이트 1(최신 버전): files.current_version ≠ member version → 그룹 제외(HOLD, SOURCE_CHANGED)
3. 게이트 2(보호): protected 루트 경로는 격리 후보 제외, backup_policy 루트는 keeper 강제(INV-07)
4. 게이트 3(직접 증거): EXACT_BYTES edge 없는 쌍은 처리 대상 아님 — 그룹 멤버는 edge 체인으로 직접 검증
5. 게이트 4(보존 범위): 바이트 동일이므로 keeper가 전체 범위를 직접 보존 (INV-03 충족)
6. 게이트 5(예약): 그룹당 keeper 1개 — 격리 후보끼리 서로의 대체가 되지 않도록 keeper는 격리 후보에서 제외
7. 최소 복제 정책: 관측 복제 수 < MinCopies → 격리 후보 0 (INV-07)
8. plans(plan_id, policy_hash, snapshot_digest=items 직렬화 SHA-256, status='DRY_RUN') + plan_items(action: KEEP/QUARANTINE_CANDIDATE, reason_code) 기록
9. JSON 보고서 export (plan_id, digest, items, 근거 경로)

## 검증 조건 (완료 판정)

`dotnet test` 통과:
1. 동일 내용 3파일(일반 2 + protected 1) → keeper=protected, 격리 후보=일반 2
2. protected 루트만 있는 그룹 → 격리 후보 0 (전부 KEEP, reason=PROTECTED)
3. backup_policy 루트 포함 + MinCopies=2 충족 못하면 → 격리 후보 0 (INV-07)
4. MinCopies=1이면 backup 루트가 keeper, 나머지 격리 후보
5. 구버전 멤버(current_version 불일치) → 그룹 제외(HOLD)
6. plan digest: 동일 입력 재생성 시 동일 digest
7. JSON 보고서: plan_id·digest·items 직렬화 파싱 검증
8. 드라이런: 계획 생성 후 파일 시스템 무변화
