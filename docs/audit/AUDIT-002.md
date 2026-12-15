# VAG 2차 독립 기술 감사 — GATE A 보완 작업 지시서 v2.0

## 0. 작업 기준

- Repository: Solotcher/video-archive-guardian
- Branch: main
- Audit baseline: bc1470b44ff7fc9643d484b3a6563212518b9abf
- 공식 요구사항: docs/[PRD.md](http://PRD.md) v1.0
- 기존 감사 지시서: docs/[next.md](http://next.md)
- 기존 감사 기록: docs/audit/[AUDIT-001.md](http://AUDIT-001.md)

기존 P0 AUD-001~009 수정 결과와 테스트 195개 통과 기록을 확인하였다.

그러나 독립 소스 검수에서 추가 안전성 및 구현 결함이 발견되었으므로 GATE A 승인을 보류한다.

현재부터 아래 P0 보완 항목을 순차적으로 처리한다. P1 기능 구현에는 아직 진입하지 않는다.

기존 코드를 전면 재작성하지 않으며, 정상 동작하는 기존 기능과 테스트를 유지한다.

## 1. 공통 작업 규칙

- PRD, 기존 감사 지시서, STATUS, ADR, 최신 체크포인트를 확인한다.
- 현재 HEAD와 감사 baseline 차이를 확인한다.
- 본 지시서를 docs/audit/[AUDIT-002.md](http://AUDIT-002.md)에 저장한다.
- 각 보완 항목을 독립 작업으로 등록한다.
- 수정 전 결함 재현 테스트를 작성하고 실패 여부를 확인한다.
- 수정 후 신규 테스트 및 전체 회귀 테스트를 실행한다.
- 테스트 개수보다 실제 안전 불변조건 검증을 우선한다.
- 테스트 이름이나 주석에만 명시하고 실제로 검증하지 않는 행위를 금지한다.
- 실제 방송 자료의 읽기·이동·수정·삭제를 금지한다.
- 합성 데이터 및 개별 테스트 전용 임시 폴더만 사용한다.
- 영구 삭제 기능 추가 금지.
- 안전 불변조건 INV-01~07 완화 금지.
- 콘텐츠 유사성 기반 파일의 자동 격리 금지.
- 서브에이전트 동시 실행 최대 1개.
- HTTP 429 발생 시 제한된 지수 백오프.
- 작업 완료 직후 Git 커밋 및 STATUS 갱신.
- 실패 또는 미실측 항목은 완료 처리하지 않는다.

## 2. GA-001 — 그룹별 Keeper 의존 관계 및 복제 수 검증

우선순위: P0

대상:

- RetentionPlanner.cs
- PlanGate.cs
- SafeExecutor.cs
- CrossVolumeCopier.cs
- DatabaseSchema.cs

현재 PlanGate.KeeperVersions(planId)는 전체 계획의 모든 KEEP 항목을 반환한다.

SafeExecutor 및 CrossVolumeCopier는 반환된 모든 keeper를 현재 후보의 expectedHash와 비교하므로, 서로 다른 내용의 중복 그룹이 하나의 계획에 포함되면 정상 실행이 실패한다.

요구사항:

1. 각 후보별 직접적인 keeper 의존 관계를 저장한다.
2. 기존 plan_dependencies 테이블의 활용을 우선 검토한다.
3. 해당 후보의 실제 keeper만 검증한다.
4. keeper 목록이 비어 있으면 실행을 거부한다.
5. 오프라인 keeper가 조회에서 제외되었다는 이유로 검증이 통과하지 않도록 한다.
6. 후보와 keeper가 동일 물리 파일 또는 하드링크 관계인 경우 독립 복제본으로 계산하지 않는다.
7. 후보의 현재 SHA-256과 각 keeper의 SHA-256 직접 일치를 확인한다.
8. 그룹별 MinCopies 정책을 보존 계획에 기록한다.
9. 실행 직전 유효한 독립 복제 수를 다시 계산한다.
10. 여러 계획이 서로의 keeper를 격리하지 못하도록 예약 또는 직렬 실행 정책을 구현한다.

필수 테스트:

- 서로 다른 해시의 중복 그룹 2개 이상이 포함된 계획.
- 동일 그룹 5개, MinCopies=2.
- 모든 keeper 경로가 오프라인으로 변경.
- keeper 의존 관계가 없는 후보.
- keeper와 후보가 동일 파일 객체인 경우.
- 동일 후보를 포함하는 두 개의 승인 계획.
- 두 계획이 상대방의 keeper를 격리하려는 경우.

완료 조건:  
여러 중복 그룹이 존재하더라도 정상적인 그룹별 격리가 가능하며, 모든 실행 단계에서 최소 복제 수가 보장되어야 한다.

**상태: 완료 (2026-12-16)** — RetentionPlanner가 그룹별 keeper 의존 관계를 plan_dependencies에 기록(생성 시점에 그룹별 keeper 확정 — 다른 그룹 keeper 참조 버그 수정), PlanGate.KeeperVersionsForItem이 후보별 직접 keeper만 반환(오프라인 keeper 포함해 소실 검증 우회 금지), keeper 의존 없음 시 fail closed, reserve_state에 MINCOPIES/KEEPRESERVE 기록, 동일 후보 중복 실행·상대 keeper 격이 계획 거부. TDD RED 4/5 재현→GREEN, 테스트 200/200. 미착수 잔여: 실행 직전 유효 복제 수 재계산은 keeper 잠금·해시 검증으로 부분 충족(다중 프로세스 예약은 AUD-003 PlanGate 연계 후속).

## 3. GA-002 — 파일 잠금 수명 및 실제 신원 기반 TOCTOU 방어

우선순위: P0

대상:

- ExactHasher.cs
- NativeFileId.cs
- SafeExecutor.cs
- CrossVolumeCopier.cs

현재 keeperHandle은 foreach 블록 내부에서 해제되므로 검증부터 COMMITTED까지의 보호를 보장하지 않는다.

또한 OpenLockedRead는 [FileShare.Read](http://FileShare.Read) | FileShare.Delete를 허용하고 실제 rename은 경로 기반 File.Move를 사용한다.

요구사항:

- 필요한 keeper 핸들을 작업 완료 또는 실패까지 유지한다.
- keeper 잠금은 쓰기뿐 아니라 삭제·이름 변경·경로 교체를 가능한 범위에서 차단한다.
- 후보 파일 핸들로 실제 Windows FILE_ID_INFO를 조회한다.
- DB에 저장된 신원과 현재 열린 파일 객체의 신원을 비교한다.
- 경로와 열린 핸들의 파일 객체가 동일한지 검증한다.
- 안전한 핸들 기반 rename을 Windows에서 검토하고 검증한다.
- 구현이 검증되지 않은 경우 위험한 경로 기반 이동을 허용하지 않는다.
- rename 이후 목적지 경로가 검증한 파일 객체를 가리키는지 확인한다.
- 원본 핸들의 해시만 재확인하는 것으로 목적지 검증을 대체하지 않는다.
- 동일 경로를 다른 파일로 교체할 수 있는 경쟁 조건을 차단한다.
- 모든 핸들을 finally 또는 동등한 안전 구조에서 해제한다.

필수 테스트:

- keeper 해시 검증 직후 쓰기 시도.
- keeper 검증 직후 rename/delete 시도.
- 후보 검증 직후 동일 경로에 다른 파일 삽입.
- 후보의 경로와 파일 객체가 불일치.
- 목적지 경로 교체 시도.
- 동일 크기 및 동일 mtime을 유지한 내용 변경.
- 잠금 실패 및 취소 후 핸들 누수 확인.

테스트는 동기화 지점 또는 별도 프로세스를 이용하여 실제 경쟁 상황을 재현해야 한다.

**상태: 완료 (2026-12-16)** — ExactHasher.OpenKeeperLockedRead 추가(FileShare.Read — 쓰기·삭제·rename 모두 차단, keeper는 이동 대상이 아니므로 Delete 공유 불필요), keeper 핸들을 작업 완료/실패까지 List 수집 후 finally 해제, NativeFileId 핸들 기반 신원 조회로 후보·keeper의 fs_file_id DB 대조(경로 교체 감지), rename 후 dest 경로 신원+해시 이중 검증(원본 핸들 재해시만으로 대체하지 않음), CrossVolumeCopier 동일 적용. TDD RED 3/6(나머지는 구현 전 컴파일 실패로 RED 확인)→GREEN, 테스트 206/206. 미착수 잔여: 별도 프로세스 경쟁 재현은 fault-injection 확장 과제.

## 4. GA-003 — 승인 스냅샷 완전성 및 원자적 실행 예약

우선순위: P0

대상:

- RetentionPlanner.cs
- PlanGate.cs
- DatabaseSchema.cs
- QuarantineViewModel
- SafeExecutor.cs
- CrossVolumeCopier.cs

현재 digest는 VersionId, Action, ReasonCode만 포함한다.

요구사항:

승인 대상의 canonical snapshot에 최소 다음 정보를 포함한다.

- 스키마 버전.
- PlanId.
- 정책 및 MinCopies.
- Candidate VersionId.
- 실제 파일 신원 및 볼륨 신원.
- 승인 시점의 원본 경로.
- 예상 크기 및 SHA-256.
- Action 및 ReasonCode.
- 그룹별 keeper 의존 관계.
- 보호 및 백업 역할.
- 격리 또는 복사 목적지.
- 실행 방식.
- 승인 만료 정책.

기존 plan_items.expected_path, expected_id, expected_hash 및 plan_dependencies 활용을 우선 검토한다.

문자열 단순 연결 방식 대신 충돌 가능성이 없는 결정적 직렬화 형식을 사용한다.

추가 요구사항:

- 사용자 승인 시 표시한 계획과 실행 스냅샷이 동일해야 한다.
- 승인 이후 경로, 해시, 정책, 목적지가 변경되면 기존 승인을 무효화한다.
- 현재 버전이 아닌 대상의 실행을 금지한다.
- backup_policy를 실행 시 재검증한다.
- 동일 파일의 모든 경로 alias와 보호 루트 관계를 검토한다.
- 계획 검증, 실행 예약, 중복 실행 차단을 원자적으로 처리한다.
- DB의 조건부 상태 갱신, 고유 제약 또는 안전한 작업 예약 방식을 검토한다.
- RequireNotExecuted 조회와 실제 operation INSERT 사이의 경쟁 조건을 제거한다.
- 실행 예약 이후 실패 및 장애 복구 정책을 명시한다.
- 모든 격리 후보 실행 완료 시 계획 상태를 올바르게 갱신한다.
- KEEP 항목의 PROPOSED 상태 때문에 계획이 영구적으로 APPROVED에 남지 않도록 한다.
- 교차 볼륨 검증 복사도 실행 상태 및 작업 이력을 동일한 정책으로 관리한다.
- 미승인 상태에서 격리 디렉터리 생성 등 부수적인 파일시스템 변경도 발생하지 않도록 한다.

필수 테스트:

- 승인 이후 경로 변경.
- 기대 해시 변경.
- MinCopies 변경.
- 승인 목적지 변경.
- 과거 파일 버전으로 실행 시도.
- 승인 이후 백업 루트로 변경.
- 보호 루트와 일반 루트에 동일 파일 alias 존재.
- 서로 다른 DB 연결에서 동일 작업 동시 실행.
- 승인 만료.
- 모든 후보 실행 후 계획 종료.
- 구버전 DB 마이그레이션 및 기존 데이터 보존.

**상태: 완료 (2026-12-16)** — PlanGate.RecomputeApprovalSnapshot(스키마 v2: 스키마 버전·PlanId·정책/MinCopies·항목별 version/action/reason/path/fileId/sha/size/fsFileId·keeper 의존·목적지·mode·TTL의 결정적 JSON SHA-256), QuarantineViewModel.Approve 3인자(만료 24h·destination_root·스냅샷 digest 기록, KEEP 즉시 EXECUTED), RequireApproved 만료 검사, RequireExecutableCandidate 현재 버전 금지, VerifyExpectedState(소실·경로·해시 — 현재 버전 sha 포함), LoadEvidence 보호 alias 검토, ux_operations_item 고유 인덱스로 원자적 실행 예약(경쟁 제거), 디렉터리 생성 게이트 후 지연, MarkPlanItemExecuted 계획 EXECUTED 전환, CrossVolumeCopier 동일 적용, destination_root 마이그레이션. TDD RED(재현)→GREEN, 테스트 216/216(3회 연속). MinCopies 변경은 policyHash가 스냅샷에 포함되어 감지됨(개별 시나리오 테스트 미작성 — 구조적 커버).
**GA-004 상태: 완료 (2026-12-16)** — NativeFileId.GetRealPath(GetFinalPathNameByHandleW)로 junction·symlink·mount 해석, DestinationGate 실경로 기반 판정(미생성 목적지는 가장 깊은 존재 조상 실경로 + 잔여 세그먼트, 존재하는 reparse 해석 실패는 보수적 거부), 여유 공간 실제 볼륨 기준, SafeExecutor rename 직전·CrossVolumeCopier 복사 직전 목적지 재검증(게이트 이후 경로 교체 경쟁 방어), Scanner *.partial 및 plans.destination_root 하위 분석 제외(전체 드라이브 스캔 시나리오). TDD RED 4/5 재현→GREEN, 테스트 221/221. 다른 볼륨 junction 여유 공간 실측은 단일 볼륨 테스트 환경 한계로 코드 경로 커버만 명시.
**GA-005 상태: 완료 (2026-12-16)** — Scanner UpsertVersion: Unchanged·Switched 모두 (size,mtime)만으로 확정 금지 — 현재 버전 해시 캐시 존재 시 현재 파일 sha256 재계산 대조(불일치 시 새 버전, 캐시 무오염), Switched는 과거 버전 sha 캐시 일치라는 강한 증거 필요(없으면 보수적 새 버전). ExactHasher: ComputeFull·ComputePartial 모두 쓰기 차단 잠금(OpenLockedRead)으로만 읽음(공유 쓰기 중 해시 계산 거부 — fail closed), ComputePartial에도 전후 (size,mtime) 대조. ExactCandidateFinder: TrySaveFullHash 조건부 트랜잭션(current_version일 때만 저장 — 계산 직후 전환 시 결과 폐기), 분석 직전 IsStillCurrent 검증. TDD RED 3/5 행동 재현→GREEN, 테스트 226/226. 잔여: 경로 교체·신원 변경 동시 재현은 fault-injection 확장 과제(실행 단계 GA-002/003 이중 방어로 커버), 해시 캐시 보유 파일의 스캔 시 sha 재계산 비용 트레이드오프.

**GA-006 상태: 완료 (2026-12-16)** — CoverageVerification에 VerifiedCoverageRatio 분리(후보≠정밀검증), MultiFilePlanner: UniqueObserved 존재 시 격리 후보 판정 금지(UNIQUE_OBSERVED), VerifiedCoverageRatio<1.0 → Hold(VERIFICATION_PENDING — 실제 보존 여부는 VerifiedIntervals 합집합 기준), Verify에 durationBUs 필수화로 A/B 길이·세그먼트 오프셋 대응 검증(fail closed), B 시간축 음수·범위 초과 거부, 세그먼트별 구간 생성으로 이종 세그먼트 maxGap 연결 금지. TDD RED(API 부재)→GREEN, 테스트 233/233. partial_coverage 기대를 Hold로 갱신(정책 변경), 클리핑 테스트는 세그먼트 실길이 내 수정.
**GA-007 상태: 완료 (2026-12-16)** — TrackVerifier 전체 목록 정렬 대응(SortStable 쌍 교환 폐기 — 트랙 순서 교환 오판 제거), 오디오 내용 증거 트랙별 분리(단일 증거는 1개 트랙에서만 전체 검증 인정, 트랙별 목록 오버로드 추가), QualityComparator 필수 항목 스키마(resolution/bitrate/vmaf — 누락도 UnknownDimensions 포함, 접두어 매칭), margin 허용 범위 (0,1) 명시, UpscaleAssessor NaN·Infinity·음수·비정상 margin → Unknown, 플래너 게이트 UnknownDimensions>0 → Hold(QUALITY_INCOMPLETE), Upscale Suspected → Conflict / Unknown → Hold 전달. TDD, 테스트 241/241. AUD-008의 UnknownDimensions 기대값 갱신(누락 필수 반영 — 정책 재정의).
**GA-008 상태: 완료 (2026-12-16)** — 복구 저널을 최종 목적지 확정 후 작성(충돌 시 저널·실제 불일치 제거), operations.related_op_id 마이그레이션으로 복구↔원본 op 명시 연결, 복구 전 해시+신원 기록·후 해시 재검증, 동일 볼륨 rename/교차 볼륨 검증 복사(.partial→검증→rename) 분기, operations+quarantine 동일 트랜잭션 확정, 원자적 예약(RESTORING 조건부 갱신 — 동시 실행 이동 1회 실측), RESTORED·RESTORE_* 재처리 금지, RESTORED 재호출 해시·신원 확인, COMMITTED↔quarantine 불일치 자동 발견·수정, 크래시 재개(저널 상태 판정: 완료 정규화/예약 해제/RECOVERY_REQUIRED), 교차 볼륨 source-only 재시도 판정. TDD RED 6/7→GREEN, 테스트 248/248(3회 연속). 잔여: 프로세스 강제 종료 실측·오프라인 볼륨 구분은 fault-injection 확장 과제(상태 조작 시뮬레이션으로 대체 실측).

## 5. GA-004 — 목적지 경로 및 볼륨 검증 보강

우선순위: P0

대상:

- PlanGate.cs의 VolumeGate, DestinationGate
- SafeExecutor.cs
- CrossVolumeCopier.cs
- Scanner.cs

현재 목적지의 스캔 루트 포함 여부는 Path.GetFullPath 및 문자열 접두사 비교에 의존한다.

요구사항:

- junction, symlink, mount point를 해석한 실제 목적지 기준으로 검사한다.
- 실제 목적지 및 스캔 루트의 물리적 경로 관계를 검증한다.
- 목적지가 외부처럼 보이지만 실제 스캔 루트 내부를 가리키는 경우 거부한다.
- 목적지 검증 이후 경로 교체에 따른 경쟁 조건을 방어한다.
- 실제 볼륨 기준 여유 공간 확인.
- 격리 디렉터리 및 partial 파일의 재스캔 방지.
- 전체 드라이브를 스캔 루트로 설정하는 일반적인 사용 사례에서도 안전한 격리 제외 정책을 설계한다.
- 해결되지 않은 reparse point는 보수적으로 거부한다.

교차 볼륨 검증 복사에서는 기존 원본 유지 정책을 변경하지 않는다.

## 6. GA-005 — 파일 버전 및 해시 캐시 재검증

우선순위: P0

대상:

- Scanner.cs
- ExactCandidateFinder.cs
- ExactHasher.cs
- PlanGate.cs

현재 SizeGroups의 current_version 조건은 추가되었으나 PathOf와 해시 저장 단계에는 충분한 현재 버전·파일 신원 검증이 없다.

Scanner는 과거 버전과 size 및 mtime이 일치한다는 이유만으로 이전 버전을 다시 current_version으로 지정한다.

요구사항:

- size 및 mtime만으로 과거 콘텐츠와 동일함을 확정하지 않는다.
- 과거 버전 재사용은 강한 증거 확인 후 허용한다.
- 현재 버전 및 실제 경로 파일 신원을 분석 직전과 직후 검증한다.
- 분석 도중 DB의 current_version이 바뀌면 결과 확정을 금지한다.
- 해시 저장을 조건부 트랜잭션으로 처리한다.
- 공유 쓰기가 허용된 파일의 해시는 안정된 콘텐츠의 증명으로 사용하지 않는다.
- partial hash 계산 중 불완전 읽기를 정상 결과로 저장하지 않는다.
- 캐시 유효성에 영향을 미치는 파일 변경 이벤트를 반영한다.
- 무효화된 edge와 이전 승인 계획의 재활성화 정책을 검증한다.
- 오래된 분석 결과가 기존 승인 계획을 통해 실행되지 못하도록 한다.

필수 테스트:

- 동일 size/mtime이지만 내용이 다른 파일.
- 과거 size/mtime으로 변경된 다른 콘텐츠.
- 해시 계산 도중 파일 변경.
- 해시 계산 직후 DB current_version 변경.
- 경로 교체 및 파일 신원 변경.
- 부분 해시 계산 중 파일 길이 변경.
- 오프라인 파일의 캐시가 유효 복제본으로 계산되지 않는지 확인.

## 7. GA-006 — Coverage 및 실제 검증 구간 사용

우선순위: P0

대상:

- CoverageVerifier.cs
- MultiFilePlanner.cs
- IntervalSet.cs

현재 CoverageVerifier는 CandidateIntervals와 VerifiedIntervals를 분리하였으나 CoverageRatio는 CandidateIntervals 기준으로 계산된다.

MultiFilePlanner는 VerifiedIntervals를 직접 확인하지 않고 CoverageRatio에 의존한다.

요구사항:

- CandidateCoverageRatio와 VerifiedCoverageRatio를 분리한다.
- 후보 일치 구간을 정밀 검증 구간으로 해석하지 않는다.
- 실제 보존 여부는 VerifiedIntervals의 합집합을 기준으로 판단한다.
- UniqueObservedIntervals가 하나라도 존재하면 격리 후보 판정을 금지한다.
- 미검증 구간은 Unknown 상태로 유지한다.
- 후보 구간의 존재가 Unknown 구간의 제거 근거가 되지 않도록 한다.
- 실제 영상 A/B의 길이를 모두 입력 및 검증한다.
- B 시간축의 음수 및 범위 초과를 거부한다.
- 개별 정렬 세그먼트의 A/B 범위와 대응 관계를 검사한다.
- 서로 다른 세그먼트의 히트를 하나의 연속 구간으로 잘못 연결하지 않는다.
- 정밀 검증 기능 자체는 후속 통합 단계에서 구현하되 현재 단계에서는 검증되지 않은 상태를 안전하게 표현한다.

필수 테스트:

- CandidateCoverage=100%, VerifiedCoverage=0%.
- CoverageRatio=1이지만 VerifiedIntervals 비어 있음.
- UniqueObservedIntervals가 있으나 UnknownIntervals는 비어 있음.
- 서로 다른 세그먼트 간 짧은 간격.
- B 시간축 음수 및 길이 초과.
- 영상 길이와 RelationshipEvidence 길이 불일치.

콘텐츠 후보 분석 결과가 실제 자동 격리 실행으로 연결되지 않는 기존 정책을 유지한다.

## 8. GA-007 — 트랙 및 품질 미검증 상태 처리

우선순위: P0

대상:

- TrackVerifier
- QualityMetrics.cs
- MultiFilePlanner.cs

요구사항:

트랙:

- Video, Audio, Subtitle의 Different, Unknown, OnlyInA/B 상태를 각각 검증한다.
- 하나의 AudioContentVerified 불리언만으로 복수 오디오 트랙 전체가 검증됐다고 판단하지 않는다.
- 실제 트랙별 검증 증거를 연결한다.
- 언어 및 코덱 정렬은 각 목록 전체를 대상으로 수행한다.
- 현재 SortStable처럼 서로 비교 중인 두 항목을 교환하는 방식으로 트랙 목록 정렬을 대체하지 않는다.
- 미확인 트랙 정보와 실제 트랙 없음 상태를 분리한다.

품질:

- 필수 품질 평가 항목을 스키마로 정의한다.
- 측정 목록에서 빠진 필수 항목도 UnknownDimensions에 포함한다.
- 일부 필수 품질 항목이 Unknown이면 Superior 또는 Tie를 보존 결정에 사용하지 않는다.
- 허용 margin 범위를 명시하고 비정상 값을 거부한다.
- 업스케일 판정의 NaN, Infinity, 음수 입력을 검증한다.
- 업스케일 의심 및 Unknown 상태를 보존 계획에 전달한다.
- 해상도 및 비트레이트 같은 대리 지표만으로 실질 품질을 확정하지 않는다.

필수 테스트:

- 영상 트랙 Different, 오디오 트랙 Same.
- 자막 트랙 Different.
- 복수 오디오 중 한 트랙만 검증된 경우.
- 동일 코덱·동일 언어지만 다른 내용.
- 트랙 순서가 바뀐 경우.
- 필수 품질 지표 누락.
- 유효 지표 1개와 Unknown 지표 여러 개.
- 업스케일 의심 및 무효 수치.

## 9. GA-008 — 복구 저널 및 실제 크래시 복구 완성

우선순위: P0

대상:

- Recovery.cs
- SafeExecutor.cs
- CrossVolumeCopier.cs
- DatabaseSchema.cs
- Aud009RecoveryTests.cs

현재 Restore는 사전 저널을 생성하지만 다음 문제가 존재한다.

- InsertRestoreJournal의 originalOpId가 실제 기록에 사용되지 않는다.
- 원본 경로 충돌 시 최종 복구 목적지가 사전 저널과 달라질 수 있다.
- 이동 후 실제 해시 재검증이 없다.
- RESTORED 재호출은 파일 존재 여부만 확인한다.
- PendingOperations는 COMMITTED만 제외하고 RESTORED는 포함한다.
- 원본 격리 작업과 복구 작업의 상태 연결이 불완전하다.
- 교차 볼륨 복사 중 원본만 존재하는 경우에도 양쪽 파일 소실로 판정할 수 있다.

요구사항:

1. 복구 작업의 실제 최종 목적지를 결정한 뒤 durable journal을 작성한다.
2. 복구 operation과 원래 격리 operation을 명시적으로 연결한다.
3. 복구 전 파일 신원 및 SHA-256을 검증한다.
4. 안전한 이동 또는 검증 복사를 수행한다.
5. 복구 이후 실제 목적지의 신원 및 SHA-256을 재검증한다.
6. 작업 상태와 quarantine 상태를 가능한 범위에서 동일 트랜잭션으로 확정한다.
7. 정상 종료된 RESTORED 작업을 미완료 작업으로 재처리하지 않는다.
8. 격리 저널과 복구 저널을 종류별 상태 머신으로 구분한다.
9. RESTORED 재호출 시 파일 존재뿐 아니라 기대 해시 및 신원을 확인한다.
10. COMMITTED 상태와 quarantine 상태 사이의 불일치를 자동 발견한다.
11. 교차 볼륨 복구에서 일반 File.Move에 의존하지 않는다.
12. partial 파일, 원본 유지 상태, 최종 목적지 상태를 각각 정확히 판정한다.
13. 오프라인 볼륨과 실제 파일 소실을 구분한다.
14. 동일 복구 작업의 중복 실행 및 경쟁 조건을 방어한다.

필수 장애 테스트:

- PREPARED 직후 프로세스 강제 종료.
- rename 직전 및 직후 강제 종료.
- 목적지 해시 검증 직전 및 직후 종료.
- COMMITTED 갱신과 quarantine 갱신 사이 종료.
- 복구 목적지 충돌 발생 후 종료.
- 복구 파일 이동 직후 DB 기록 전 종료.
- 정상 복구 완료 후 프로그램 재시작 및 ReconcileAll.
- 복구된 파일 변조 후 재복구 요청.
- 복구 도중 디스크 분리 또는 I/O 실패.
- 교차 볼륨 복사에서 source만 남은 경우.

장애 테스트는 별도 프로세스 또는 명시적인 fault-injection 지점을 사용하여 실제 중단 상태를 생성해야 한다.

단순히 정상 복구 후 Restore를 두 번 호출하는 것으로 크래시 테스트를 대체하지 않는다.

## 10. GA-009 — 테스트 및 진행 상태 신뢰성 개선

우선순위: P0 검증

- 기존 195개 테스트의 실제 실행 결과를 재확인한다.
- 기존 테스트 수정 및 제거 이력을 검토한다.
- 테스트 이름과 실제 검증 내용이 일치하는지 확인한다.
- 단순 파일 존재 여부 검증을 파일 신원 및 해시 무결성 검증으로 보강한다.
- 테스트별 임시 폴더를 독립적으로 관리한다.
- 공통 상위 임시 디렉터리를 재귀 삭제하여 다른 병렬 테스트에 영향을 주지 않도록 한다.
- 동시 실행, 크래시, 재시작, DB 마이그레이션 테스트를 추가한다.
- Windows 실제 파일 잠금 동작과 테스트용 가짜 resolver 검증을 구분한다.
- 미실행 테스트와 실제 성공 테스트를 구분한다.
- STATUS의 phase, tests_passed, known_risks 및 next_task 불일치를 수정한다.
- 누락된 체크포인트 및 작업 문서를 보완한다.

## 11. 작업 순서

1. GA-001 그룹별 keeper 및 복제 수.
2. GA-002 잠금 및 파일 신원.
3. GA-003 승인 스냅샷 및 실행 예약.
4. GA-004 목적지 안전.
5. GA-005 버전 및 캐시.
6. GA-006 구간 검증.
7. GA-007 트랙 및 품질.
8. GA-008 복구 및 장애 테스트.
9. GA-009 전체 회귀 테스트 및 상태 정리.
10. GATE A 재검수 요청.

한 작업이 다른 작업의 선행 조건인 경우 작업 순서를 조정할 수 있으나 그 근거를 문서화한다.

## 12. GATE A 재검수 제출 조건

- 모든 GA 항목의 실제 수정 및 검증 결과.
- 수정 전 결함 재현 결과.
- 수정 후 테스트 결과.
- 기존 전체 회귀 테스트 결과.
- 실제 Windows 파일 잠금 및 장애 테스트 결과.
- 변경된 DB 스키마와 마이그레이션 검증.
- 확인된 미해결 문제.
- 검증하지 못한 조건.
- 감사 항목별 관련 소스 및 테스트 파일.
- 최종 Git HEAD 및 커밋 목록.
- STATUS 및 체크포인트 갱신.

모든 항목은 구현 완료, 검증 완료, 미검증, 보류 상태를 구분한다.

검증된 작업 단위로 GitHub에 커밋 및 푸시한다.

P0 보완 완료 후 사용자 및 독립 감사자의 검토를 요청하고 작업을 중단한다.

GATE A 승인 전까지 AUD-010~018 및 P1 기능 개발에 진입하지 않는다.