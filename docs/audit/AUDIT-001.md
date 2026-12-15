# 독립 기술 감사 항목 등록 (AUDIT-001)

- 등록일: 2026-12-15 | 기준: `docs/next.md` v1.0 (감사 baseline 커밋 `20bf1c2`)
- 원칙: 기존 구현 전면 재작성 금지, 검증된 모듈·테스트 유지, 작업 단위 수정. **P0 안전성 결함 우선**, P0 완료 전 P1 진입 금지.
- 방식: 수정 전 **재현 테스트 작성 → 기존 코드 실패 확인 → 수정 → 신규+전체 회귀 테스트** (TDD).
- 공통 금지: 실제 방송 원본 접근 금지, 영구 삭제 기능 추가 금지, INV-01~07 완화 금지, 테스트 기준 하향 금지.

## P0 — 데이터 안전성 및 판정 결함

| 작업 ID | 항목 | 대상 | 검증 조건(요약) | 상태 |
|---|---|---|---|---|
| AUD-001 | Keeper 재검증·TOCTOU 방어 | SafeExecutor, CrossVolumeCopier | keeper 신원·SHA-256 재검증, 파일 공유 잠금, 검증↔이동 사이 변경 방어, fail closed, 캐시 해시 임의 확정 금지 | **완료** (CP-024, TDD RED 4/6 재현→GREEN, 테스트 154/154) |
| AUD-002 | 최소 복제 수 정책 | RetentionPlanner | 격리 후 남는 독립 복제 ≥ MinCopies, 하드링크 미산입, 오프라인·손상 제외, 실행 직전 재확인 | **완료** (격리 수 = members−MinCopies로 제한, 하드링크 단일 version 수렴 확인, TDD RED 2/4 재현→GREEN, 테스트 158/158 — 실행 직전 재확인은 AUD-001 keeper lock+해시 검증으로 부분 충족, 남은 부분 AUD-003과 연계) |
| AUD-003 | 승인 계획 무결성·실행 권한 | RetentionPlanner, SafeExecutor, CrossVolumeCopier, QuarantineViewModel | 불변 스냅샷, canonical digest 재계산, DB 대조, FileId·경로·Action·해시 검증, 우회 호출 방어, 재사용 방지, protected 재검증 | **완료** (CP-025: DB 단일 진실 원천 전환 — planId+versionId 식별자 실행, PlanGate 공용 게이트, 승인 DB 기록·digest 재계산 대조·중복 방지·protected 재검증, TDD RED 9/9→GREEN, 테스트 159/159) |
| AUD-004 | 동일/교차 볼륨 분리 | SafeExecutor, CrossVolumeCopier | 볼륨 ID 기반 판단, junction·mount 우회 방어, 교차 볼륨은 검증 복사+원본 유지, 여유 공간 확인, 격리 디렉터리 스캔 제외 | **완료** (CP-026: VolumeGate·DestinationGate, resolver 주입, junction 우회 불가 실측, TDD RED→GREEN, 테스트 167/167) |
| AUD-005 | 파일 버전·캐시 무결성 | ExactCandidateFinder, Scanner, DatabaseSchema | 현재 버전만 후보 대상, 과거 버전 해시 오기록 방지, 신원 대응 검증, 분석 중 변경 금지, 경로 임시 ID 구분, 오래된 edge 무효화 | **완료** (SizeGroups current_version 전용 조회, 과거 버전 해시 오기록 방지, Scanner Switched 전환, STALE edge 무효화, 임시 ID 접두 구분, TDD RED 4/5 재현→GREEN, 테스트 172/172) |
| AUD-006 | CoverageVerifier 정확성 | CoverageVerifier, TemporalAligner, IntervalSet | segments 실사용, A/B 양축 검증, 역행·반복·충돌 처리, 히트 간격 연결 금지, Unknown 분리, 실제 길이 내 제한 | **완료** (segments 실사용 필터링[tA∈세그먼트+오프셋 일치], B 단조성 역행 제외, 범위 클리핑, 4종 구간 분리[Verified·Unique는 미수행 시 빈 목록 — INV-01], ratio 클램프, TDD RED 6/6→GREEN, 테스트 178/178) |
| AUD-007 | 트랙 보존 판정 보강 | TrackVerifier, MultiFilePlanner | Different/Unknown 격이 금지, 메타데이터만으로 내용 동일 확정 금지, 다중 트랙 대응, 메타 누락≠부재 | **완료** (TrackComparison 확장[HasUncertainTrack·AudioContentVerified], audioContentEvidence 입력[지문 Different 격상·Same 검증됨], Unknown·미검증 오디오 격이 금지[Hold TRACK_CONTENT_UNVERIFIED], 다중 트랙 언어 기준 대응 정렬, TDD RED→GREEN, 테스트 186/186) |
| AUD-008 | 품질 비교 fail closed | QualityMetrics, MultiFilePlanner | 지표 없음=Tie 아님(Unknown), NaN·Infinity 거부, UnknownDimensions 실측 기준, 업스케일 의심=REVIEW, 해상도·비트레이트만으로 확정 금지 | **완료** (QualityVerdict.Unknown 추가 — 빈 목록 Unknown, NaN·Infinity·무효 margin Unknown 차원 처리+판정 제외, UnknownDimensions 실측 카운트, 업스케일 Unknown 연계, TDD RED 3/5 재현→GREEN, 테스트 191/191) |
| AUD-009 | 복구 저널·장애 대응 | Recovery | 복구 사전 저널, 이동 후 해시 재검증, 멱등 복구, COMMITTED↔상태 크래시 처리, 교차 볼륨 복구 경로, fail closed | **완료** (Restore에 사전 저널 RESTORE_PREPARED 기록[파일 이동에 선행], 복구 전 해시 검증, 이동 후 원본 저널 phase RESTORED 갱신, 멱등 재개[RESTORED 재호출 시 현재 위치 검증 반환], fail closed, TDD RED 3/4 재현→GREEN, 테스트 195/195) |

**P0 완료 전 실제 격리 기능을 실사용 가능 상태로 표시하지 않는다.**

## P1 — 기능 구현 및 통합 (P0 완료 후 진입)

| 작업 ID | 항목 | 요약 |
|---|---|---|
| AUD-010 | Scanner 개선 | 확장자·미디어 확인, recursive 적용, 보호 루트 초기화 방지, 부분 실패≠완료, 취소·재개, 녹화 중 안정화, 물리 매핑 |
| AUD-011 | TemporalAligner 성능·정확성 | O(N²) 해소, 단조성 확인, 멀리 떨어진 히트 합침 금지, 드리프트 분류 |
| AUD-012 | CandidateIndex 개선 | 실제 메모리 상한, 저정보 정책, top-K 절단 미탐 명시, PDQ 비교, 지속 저장 |
| AUD-013 | 통합 파이프라인 | 14단계 흐름 연결, JobStore·ResourceManager 연결, 모드 차이, 부분 실패 격리 |
| AUD-014 | 실제 GUI 연결 | MainWindow-ViewModel 연결, 실제 실행·상호작용 검증(UI 테스트만으로 완료 판정 금지) |
| AUD-015 | 실제 품질 평가 엔진 | FFmpeg 기반 지표 추출, 정렬 구간 비교, VMAF 참조 신뢰성 |
| AUD-016 | 현실적 대용량 검증 | 100만~1000만 지문 부하, recall/precision, CPU/GPU 경로 — **장시간 실측 없이 완료 처리 금지** |

## P2 — 문서 및 배포 보완

| 작업 ID | 항목 | 요약 |
|---|---|---|
| AUD-017 | 릴리스 검증 | LGPL 전략 검증, 전이 의존성 SBOM, 배포 manifest 하위 포함, 클린 VM, 전체 이력 민감정보 검사 |
| AUD-018 | 진행 상태 문서 정합성 | STATUS·README·체크포인트 상태 일치, 구현/통합/검증/릴리스 구분 |

## 진행 순서 (next.md §5)

STEP 00(본 등록) → STEP 01(AUD-001~005) → STEP 02(AUD-006~008) → STEP 03(AUD-009) → **GATE A**(P0 전체 회귀+독립 검수) → STEP 04+(P1, **사용자 검토 후**)

## 현재 상태 재검증 (STEP 00 실측)

- Git HEAD = 감사 baseline `20bf1c2` 동일, origin/main 동기화, 작업 트리 클린(next.md untracked만 존재 — 본 커밋에 포함)
- 전체 테스트 최종 실측: **147/147 통과** (감사 이전 기준 — AUD 작업마다 재실행)
- 미해결: AUD-001~009 전체 미착수 상태에서 24h soak·clean VM 등 미실측 항목 존재(이전 보고와 일치)
