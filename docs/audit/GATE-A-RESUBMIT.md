# GATE A 재검수 제출 — 감사 보완 v2 (GA-001~009)

- 제출일: 2026-12-16
- 최종 HEAD: main (커밋 목록은 §11)
- 테스트: **250/250 통과, 건너뜀 0** (dotnet test 실측, 3회 이상 반복 확인)
- 상태 구분: 각 항목을 **완료 / 검증 완료 / 미검증 / 보류**로 표기

## 0. 요약

1차 감사(AUDIT-001) P0 전건 완료 후 2차 감사(next2.md)가 지적한 GA-001~009를 TDD(재현 RED→수정 GREEN→전체 회귀)로 완료했다.
모든 작업은 sequential-thinking 설계 → 재현 테스트 → 구현 → 회귀 → 커밋·푸시 순서로 수행됐고, 각 항목 완료 직후
STATUS·체크포인트(CP-032~040)·work.log를 갱신했다. **콘텐츠 유사성 후보는 자동 격리 실행과 분리된 기존 정책(INV-01~07)을 유지한다.**

## 1. 항목별 결과

| 항목 | 내용 | 상태 | 핵심 검증 |
|---|---|---|---|
| GA-001 | 그룹별 keeper 의존 관계 plan_dependencies 기록 | 완료 | 후보별 직접 keeper만 검증, keeper 없음 fail closed, 이종 그룹 독립 격이 |
| GA-002 | keeper 잠금 수명(쓰기·삭제·rename 차단)·핸들 신원 대조 | 완료 | FileShare.Read 잠금 실측, fs_file_id DB 대조, dest 신원+해시 이중 검증 |
| GA-003 | 승인 스냅샷 canonical화·원자적 실행 예약 | 완료 | 결정적 JSON SHA-256(스키마 v2), 만료·현재버전·목적지 바인딩, ux_operations_item |
| GA-004 | 목적지 실경로 검증 | 완료 | junction→스캔루트 내부 거부, dangling reparse 보수적 거부, 실볼륨 여유공간, rename 직전 재검증 |
| GA-005 | 버전·해시 캐시 재검증 | 완료 | size/mtime 단독 판정 금지(sha 캐시 대조), 쓰기 차단 잠금 해시, 조건부 저장 |
| GA-006 | Coverage·실제 검증 구간 | 완료 | VerifiedCoverageRatio 분리, VERIFICATION_PENDING Hold, UniqueObserved 금지, B축 검증, 세그먼트별 구간 |
| GA-007 | 트랙·품질 미검증 처리 | 완료 | 전체 목록 정렬(SortStable 폐기), 트랙별 오디오 증거, 필수 지표 스키마, 업스케일 전달 |
| GA-008 | 복구 저널·크래시 복구 | 완료 | 최종 목적지 확정 후 저널, related_op_id, 전후 해시·신원 검증, 원자적 예약, 크래시 재개 |
| GA-009 | 테스트·상태 신뢰성 | 완료 | 248→250 테스트 전부 실행(건너뜀 0), 공유 임시 디렉터리 재귀 삭제 제거, 마이그레이션 멱등 실측 |

## 2. 수정 전 결함 재현 결과 (RED 실측)

- GA-001: 이종 그룹 keeper 혼용으로 정상 실행 실패 — 테스트로 재현 후 수정(Ga001GroupTests)
- GA-002: keeper 쓰기·삭제 무차단, fs_file_id 미대조 — 3/6 행동 RED 실측(Ga002LockTests)
- GA-003: 기대 해시 변경·소실·만료·목적지 변경 무검사, plan EXECUTED 전환 없음 — RED 실측(Ga003SnapshotTests)
- GA-004: junction으로 스캔 루트 내부 목적지 통과, dangling reparse 무검사 — 4/5 RED 실측(Ga004DestTests)
- GA-005: 동일 size/mtime 내용 변경이 Unchanged로 통과(캐시 오염), 공유 쓰기 중 해시 계산 — 3/5 RED(Ga005VersionTests)
- GA-006: 후보 커버리지를 정밀 검증으로 해석, 이종 세그먼트 연결, B축 무검증 — API 부재 RED(Ga006CoverageTests)
- GA-007: 트랙 순서 교환 Different 오판, 단일 증거 만능, 필수 지표 누락 미반영 — RED(Ga007TrackQualityTests)
- GA-008: 저널·실제 목적지 불일치, 이동 후 무검증, RESTORED 재처리 — 6/7 RED(Ga008RecoveryTests)

## 3. 수정 후 테스트 결과

- 전체 250개(신규 GA 테스트 43개 포함) 실패 0, 건너뜀 0 — `dotnet test` 3회 이상 반복 확인
- 테스트 추가(신규 파일): Ga001GroupTests, Ga002LockTests, Ga003SnapshotTests, Ga004DestTests, Ga005VersionTests,
  Ga006CoverageTests, Ga007TrackQualityTests, Ga008RecoveryTests, Ga009HygieneTests, TestTemp 헬퍼

## 4. 기존 테스트 수정·제거 이력 (GA-009 검토)

- **수정(정책 변경 반영 — 전부 커밋 메시지·주석에 근거 기록)**:
  - QuarantineViewModel.Approve 3인자화(GA-003 목적지 바인딩) — 관련 테스트 호출부 갱신
  - StorageTests: 스키마 버전 1→2 기대 갱신
  - Aud005CacheTests: 되돌아간 파일 Switched에 sha 증거 제공(쌍둥이+캐시) — GA-005 정책
  - MultiFilePlannerTests partial_coverage: Conflict→Hold(VERIFICATION_PENDING) — GA-006 정책
  - Aud006/CoverageVerifierTests: Verify durationBUs 파라미터 추가, 세그먼트 실길이 내 수정
  - Aud008/QualityMetricsTests: UnknownDimensions 기대값 갱신 — GA-007 필수 항목 정책(AUD-008 확정 재정의)
  - Ga001GroupTests: 간헐 실패 원인 제거 — `OriginalPath.Contains("a2")`가 임시 GUID와 오탐(확률 ≈11%) →
    파일명 정확 비교. 제품 결함 아님, 진단 덤프 헬퍼 유지
- **제거**: 없음(테스트 삭제 0). 진단용 임시 테스트(Ga008ProbeTests)는 작성 후 같은 세션에 삭제.

## 5. 파일 존재 → 신원·해시 검증 보강

- 격이 dest: 파일 객체 신원(FILE_ID_INFO)+해시 이중 검증(GA-002/003)
- 복구: 복구 전 신원·해시, 복구 후 해시 재검증, RESTORED 재호출 신원 확인(GA-008)
- 캐시: 해시 캐시 보유 파일 재스캔 시 sha 재계산 대조(GA-005)

## 6. 테스트 임시 폴더 독립 (GA-009)

- 기존: 각 Dispose가 공유 상위(`%TEMP%\vag-*`)를 재귀 삭제 — 병렬 간섭 위험
- 수정: `TestTemp.RemoveOwn` 헬퍼 — 클래스 고유 guid 디렉터리와 db 파일만 삭제, 공유 상위는 보존. 20개 파일 일괄 적용

## 7. 동시·크래시·재시작·마이그레이션 테스트

- 동시: 승인 실행 예약(GA-003 ux_operations_item), 복구 예약(GA-008 RESTORING 조건부 갱신) — Task.WhenAll 실측
- 크래시: 저널·quarantine 상태 조작으로 크래시 직후 재현(PREPARED 직후, 상태 확정 사이) → 재개 판정 실측(GA-008)
- 재시작: Recovery.ReconcileAll 판정 규칙 실측(Committed/Retryable/RecoveryRequired)
- 마이그레이션: v1→v2 컬럼 추가(pragma 확인), 재오픈 멱등, 버전 기록 단일화(Ga009HygieneTests)

## 8. Windows 실제 잠금 vs 가짜 resolver 구분

- 실제 잠금: GA-002 keeper FileShare.Read 쓰기·삭제·rename 차단, GA-005 쓰기 핸들 보유 중 해시 거부 — **실제 파일시스템 실측**
- 가짜 resolver: 볼륨 판별 실패/교차 판정(Aud004)은 resolver 주입으로 격리 — 테스트 이름과 주석에 명시

## 9. DB 스키마·마이그레이션 검증

- 변경: plans.destination_root 추가, operations.related_op_id 추가, ux_operations_item 고유 인덱스, schema_migrations v2
- 검증: pragma_table_info 확인, 재오픈 멱등, 기존 DB 호환(존재 확인 후 ALTER) — Ga009HygieneTests

## 10. 미해결·미검증 (정직한 기록)

- **미검증**: 24시간 soak, clean VM 검증(1차 감사부터 미실측 — 유지)
- **미검증**: 실제 프로세스 강제 종료(Kill) 크래시 — 상태 조작 시뮬레이션으로 대체(fault-injection 확장 과제)
- **미검증**: 교차 볼륨 복구 복사 경로·오프라인 볼륨 구분(단일 볼륨 테스트 환경 한계 — 코드 경로 커버만)
- **미검증**: MinCopies 변경 시나리오 개별 테스트(policyHash 구조적 커버)
- **보류**: 정밀 검증(L6 경계 재검증) 구현 — GA-006에서 미검증 상태의 안전 표현(Hold)까지 완료, 구현은 후속 통합 단계
- **보류**: 승인 만료 TTL(24h) 코드 고정값 — 정책 설정화 미착수
- **관찰**: 해시 캐시 보유 파일의 스캔 시 sha 재계산 비용(정확성 우선 트레이드오프), GA001 그룹 테스트 1회 간헐 실패는
  GUID 오탐으로 규명·제거(이후 20+회 연속 통과)

## 11. 최종 HEAD·커밋 목록 (GA 구간)

- fedb7e3 이후: GA-009 커밋(본 문서·CP-040)
- GA 커밋: 0bf5347(GA-001), 078d472(GA-002), 8dbafe8(GA-003), c40b254(GA-004), d0ec99b(GA-005),
  0193d63(GA-006), e381382(GA-007), 3e19c96(GA-008) + CP 문서 커밋들
- 전체: `git log --oneline` 56+ 커밋, main = origin/main 동기화

## 12. 항목별 소스·테스트 파일

- GA-001: src/Archive.Application/{RetentionPlanner,PlanGate,SafeExecutor,CrossVolumeCopier}.cs — tests/Unit/Ga001GroupTests.cs
- GA-002: src/Archive.Application/{ExactHasher,NativeFileId,SafeExecutor,CrossVolumeCopier}.cs — tests/Unit/Ga002LockTests.cs
- GA-003: src/Archive.Application/{PlanGate,SafeExecutor,CrossVolumeCopier,RetentionPlanner}.cs,
  src/Archive.Desktop/ViewModels/ViewModels.cs, src/Archive.Storage/Database.cs — tests/Unit/Ga003SnapshotTests.cs
- GA-004: src/Archive.Application/{NativeFileId,ExactHasher,PlanGate,Scanner}.cs — tests/Unit/Ga004DestTests.cs
- GA-005: src/Archive.Application/{Scanner,ExactHasher,ExactCandidateFinder}.cs — tests/Unit/Ga005VersionTests.cs
- GA-006: src/Archive.Application/{CoverageVerifier,MultiFilePlanner}.cs — tests/Unit/Ga006CoverageTests.cs
- GA-007: src/Archive.Application/{CoverageVerifier(TrackVerifier),QualityMetrics,MultiFilePlanner}.cs — tests/Unit/Ga007TrackQualityTests.cs
- GA-008: src/Archive.Application/Recovery.cs, src/Archive.Storage/Database.cs — tests/Unit/Ga008RecoveryTests.cs
- GA-009: tests/Unit/TestTemp.cs + 20개 테스트 Dispose — tests/Unit/Ga009HygieneTests.cs
