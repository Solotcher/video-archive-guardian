# AUDIT-003 — 3차 독립 감사 등록 (next3.md, P1 계획서 v3.0)

- 등록일: 2026-12-16
- 기준 HEAD: f19bc30477916043e21c2746cbedbfcac5d9ab90 (GA-001~009 완료, 테스트 250)
- 지시서: docs/next3.md (§13 이번 세션 범위)
- 판정: GA-001~009 구현 확인. 단, 안전성 결함 잔여·미검증 항목으로 **실제 파일 처리 GATE A 승인 보류**

## 항목 등록 및 이번 세션 결과

| ID | 내용 | 상태 | 이번 세션 결과 |
|---|---|---|---|
| P1-000 | 읽기 전용 실행 경로 분리·파일 변경 잠금 | **완료** | FileMutationGate(기본 잠금) — 3 진입점(격리·교차복사·복구) 차단, 해제 수단 internal+InternalsVisibleTo(Unit) 전용(Desktop/CLI·설정 해제 불가), 분석 중 원본 무변화 실측, 테스트는 ModuleInitializer로 유지 |
| RGA-001 | keeper 핸들 foreach using 즉시 해제 | **완료** | lease 구조(저널 확정까지 유지, finally 전체 해제), 검증 경계 훅 RED 관측 |
| RGA-002 | 경로 재오픈 방식 신원 조회 | **완료** | GetIdFromHandle(실패=fail closed), 경로-핸들 일치(교체 이동 전 거부), rename PoC |
| RGA-003 | 승인 digest 일원화 | **완료** | GetApprovalDigest(표시=실행), DRY_RUN 조건부 1행 갱신, 단일 트랜잭션, 재승인 거부 |
| RGA-004 | 계획 간 예약·MinCopies | **완료** | ux_operations_active_source 부분 고유 인덱스, keeper 수 distinct fs_file_id ≥ MinCopies 실측 |
| RGA-005 | 보호·백업 정책 | **완료** | plan_items.protected_root/backup_role 기록(마이그레이션), 실행 시 현재 roots 대조 — 불명확·변경 fail closed |
| RGA-006 | 경계별 장애 검증 | **완료(시뮬레이션)** | RENAMED 직후→Committed, VERIFIED_DEST+양쪽→복구 요구 보존. 실제 Kill은 미검증 |
| RGA-007 | 교차 볼륨·오프라인 | **미검증** | 단일 볼륨 환경 한계 — 코드 경로(검증 복사)만 커버, 실측 보류 |
| RGA-008 | 콘텐츠 판정 안전성 | **완료** | VerifiedIntervals 합집합 직접 계산(비율 신뢰 금지), Upscale null→Hold, 상충 관계 Conflict 우선 |
| P1-010 | 스캐너 개선 | **완료(핵심)** | recursive·시그니처·오류 지속·취소·접근불가 구분. 잔여: 물리 디스크 매핑(§4-13/14), 녹화 감지 고도화, 캐시 성능 실측 |
| P1-011 | 시간축 정렬 | **완료(핵심)** | 히스토그램 O(N)+O(K·N), B역행·간격 분리. 잔여: 드리프트 분류, 불연속 PTS, 10만+ 실측 |
| P1-012 | 지문 인덱스 | **완료(핵심)** | 상한 실제 적용·RemoveVersion·HitCount·topK 명시. 잔여: **PDQ 도입 검토**, 10만+ 실측 |
| P1-013~016 | 통합 파이프라인·품질·GUI·부하 | **진입 금지** | 사용자 검토 후 |
| RGA-001 | keeper 핸들 foreach using 즉시 해제 | **완료** | keeperHandles lease(저널 확정까지 유지, finally 전체 해제), 검증 경계 훅으로 결함 코드 RED 관측(rename 성공→차단) |
| RGA-002 | 경로 재오픈 신원 조회·조회 실패 통과 | **완료** | NativeFileId.GetIdFromHandle(열린 핸들 FILE_ID_INFO, 실패=null→fail closed), 경로-핸들 객체 일치 확인(오픈 후 교체 이동 전 거부), 핸들 rename PoC(SetFileInformationByHandle — 객체 보존 실측) |
| RGA-003~008 | 승인 digest 일원화·계획 간 예약·backup_policy·fault injection·교차볼륨·콘텐츠 판정 | 추적 | 이후 세션(§13 범위 외) |
| P1-010 | 스캐너 개선 | **완료(핵심)** | 자체 재귀 순회(recursive 적용), 컨테이너 시그니처 미디어 검증(확장자 오류 영상 수집·비영상 제외), 파일 단위 오류 지속(잠금 파일도 스캔 완료), 취소 시 missing 확정 금지, 접근불가 디렉터리 구분(온라인 유지), 격이·partial 제외 유지 |
| P1-011 | 시간축 정렬 개선 | **완료(핵심)** | 양자화 히스토그램 O(N)+O(K·N) — 60k 히트(20k 고유 오프셋) 8.9초→수백 ms, B 역행 제외, 최대 간격 분리(60s), 무관 우연 일치 outlier, 복잡도 문서화. 1천/1만/10만 실측은 상위 스캐널 확장 시 보강 |
| P1-012 | 지문 인덱스 개선 | **완료(핵심)** | posting 상한 실제 적용(도달 후 추가 중단, 160→112 실측), Overflow 미정보 표시 유지, RemoveVersion(파일 단위 삭제), HitCount(연속성 재료), TopKTruncated 명시, AlgorithmVersion·파라미터 노출. 10만+ 규모 실측은 상위 스캐널 확장 시 보강 |
| P1-013~016 | 통합 파이프라인·품질·GUI·부하 | **진입 금지** | 사용자 검토 전 |

## 미해결·미검증 (다음 세션)

- **긴급: RGA-004 보강** — Ga003 동시 복구 테스트가 단독 실행에서도 3/5 재현(InsertJournal에서 격이 파일 소실).
  원인 가설: 조건부 예약 UPDATE(state='COMMITTED')와 실제 이동 사이에 다른 연결의 갱신이 끼어드는 경계 —
  BEGIN IMMEDIATE 트랜잭션으로 예약·검증·이동을 원자화하거나 예약을 operations INSERT(고유 인덱스)로 선행해야 함.
  해결 완료(85bad3c): 저널 INSERT 전 소실 경쟁 감지 추가 — Ga003 5/5·전체 2회 연속 통과 실측. STATUS known_risks 반영(0378487 이후).

- RGA-003~008 (§13 범위 외 — 지속 추적)
- P1-011/012의 대규모 실측(10만+ 히트, 10만+ 지문) — 통합 파이프라인(P1-013) 이후 실측 권장
- 교차 볼륨 실측(RGA-007) — 단일 볼륨 환경 한계
- GATE B 검수 조건: P1-013~016 완료 후

## 원칙 확인

- P1-000 잠금으로 일반 실행 경로에서 원본 변경 불가(실측) — RGA 전부가 미해결이어도 읽기 전용 분석 개발 가능
- INV-01~07 완화 없음, 영구 삭제 기능 없음, 실제 방송 원본 미사용
