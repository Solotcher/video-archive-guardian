# Video Archive Guardian — 4차 독립 감사 보완 및 읽기 전용 실사용 준비 지시서 v4.0

- 작성일: 2026-12-17 (KST)
- 저장소: https://github.com/Solotcher/video-archive-guardian
- 확인 브랜치: `main`
- 확인 HEAD: `cfa0635e1108b4d8269bc3d7a5468b4259c14366`
- 마스터: `docs/PRD.md` v1.0 / 이전 지시서: `docs/next.md`, `docs/next2.md`, `docs/next3.md`
- 기준 체크포인트: CP-054~056, CP-055 UI 보완(4a9ce78), `docs/STATUS.md`, `docs/gate/GATE-B-SUBMISSION.md`, `docs/audit/AUDIT-003.md`
- 본 지시서는 사용자 채팅에 전달할 승인안이다. 사용자가 이 문서를 실행하라고 전달하는 경우 §2의 제한된 개발 범위에 한해 승인으로 간주한다. 파일 변경 기능의 실사용 승인이나 OS 보안 설정 변경 승인은 포함하지 않는다.

## 0. 목표 및 현재 판정

읽기 전용 MVP를 수 TB 규모 아카이브에 적용 가능한 수준으로 개선한다. 목표 우선순위는 **원본 보존 > 정확한 콘텐츠 판정 > 사용자 검토 편의 > 처리 속도**다. 중복 제거율 자체를 성공 기준으로 삼지 않는다.

기록상 374/374(Category!=Load)와 RGA-002 단독 4/4가 통과했다. 이는 저장소 기록이지 이번 검토에서 재실행한 결과가 아니다. CP-054 Quick 부하: 1만 파일 스캔 75.6초, 정확 중복 탐색 41.7초, 499/499; 5만 파일 스캔 1508.4초, 정확 중복 탐색 545.5초, 999/999. 전체 지문 부하 실측이 아니다. CP-056 합성 코퍼스 정답 5쌍 recall/precision 1.0은 해당 코퍼스에서만 유효하다. 오디오 오프셋 ±64청크, 저정보·반복 화면, 멀티트랙, 정밀 경계 및 품질 임계값 등의 한계는 계속 추적한다.

GATE B는 **독립 검수 전/조건 재확인 필요**. GATE A는 보류, GATE C는 미승인이다. `GATE-B-SUBMISSION.md`는 CP-054~056보다 오래된 테스트 수, 부하 상태, 시작 오프셋 제한을 담고 있고, 고유 구간을 구조상 구분하는 것과 실제 검증하는 것을 혼용한다. 문서와 코드가 모순될 때 실제 재현과 마스터 PRD를 기준으로 정정한다.

## 1. 공통 실행 규칙

1. 최초에 `git status --short`, `git branch --show-current`, `git rev-parse HEAD`, `git log -8 --oneline`, `git remote -v`를 확인한다. 원격 상태 확인은 읽기 전용으로 진행한다. 최신 HEAD가 본 문서와 다르면 차이를 검토하고 완료 작업을 재실행하지 않는다. 사용자의 미커밋 수정은 보존하며 강제 reset/clean/rebase 금지.
2. PRD 및 기존 지시서, STATUS, CP-054~056, 감사 기록, ADR을 읽고 작업별 현행 코드/테스트를 확인한다. 이 문서는 기존 요구를 삭제하지 않는다. 명시적 변경은 §2에 한정한다.
3. 본 지시서를 `docs/next4.md`로 저장하고 `docs/audit/AUDIT-004.md`를 신규 작성한다. 이전 감사 원문은 보존한다. 신규 작업 ID `N4-00`~`N4-10`으로 기록한다.
4. 서브에이전트 동시 실행 최대 1개. 작업 카드도 순차 실행한다. HTTP 429는 제한된 지수 백오프, 지속 실패 시 중단/기록. 한 세션에 모든 작업을 억지로 끝내지 않는다. 자원 제한이나 외부 승인이 필요한 카드는 BLOCKED로 남기고 독립 작업으로 진행할 수 있다. 선행조건 의존 카드는 진행 금지.
5. TDD: 수정 전 재현/RED, 최소 수정, GREEN, 관련 회귀. 실행 명령·exit code·시간·테스트 수·측정 데이터 및 정확한 재개 위치를 기록한다. 전체 회귀는 `dotnet test VAG.slnx --filter 'Category!=Load'`를 기준으로 실제 프로젝트/필터 호환성을 확인해 실행한다. 실제 Load는 별도 실행한다. RGA-002 단독과 전체 실행의 중복 집계 여부를 명시한다. 실패/건너뜀/미실행은 통과가 아니다. 테스트 약화, 삭제, 임계값 끼워 맞추기, 무근거 skip 금지.
6. 카드 완료마다 `docs/STATUS.md`, `docs/checkpoints/CP-057...`(다음 미사용 번호), 감사 결과를 갱신한다. 체크포인트에는 시작/종료 HEAD, 변경 파일, 결과, 한계, 다음 카드/단계를 명시한다. README의 오래된 Phase 1 상태는 N4-00에서 바로잡는다.
7. 이번에는 자동 commit/push/merge 금지(기존 next3의 자동 푸시 지침을 이번에 한해 변경하는 제안). 변경사항과 검증 결과를 보고하고 사용자 승인 후 작업 단위별 커밋/푸시한다. 사용자 별도 지시가 명시되면 그 범위만 수행한다.
8. 실제 방송 원본 파일 및 실제 아카이브 경로는 접근·수정·이동·삭제·업로드하지 않는다. 합성 fixture 또는 사용자가 별도로 제공한 폐기 가능한 테스트 사본만 사용한다. 테스트 폴더는 명시적 allowlist, 정규화된 경로, reparse point 및 하드링크 검사로 격리한다. 테스트 DB/캐시도 분리. 삭제가 필요하면 자체 생성한 scratch만 대상으로 제한하고 경로 검증 후 수행한다.
9. INV-01~07, `FileMutationGate`, P1-000 잠금 유지. CLI/Desktop/설정/디버그 플래그를 통한 우회 금지. 일반 실행에서 격리/이동/복구/영구 삭제 기능 노출·활성화 금지. 격리 권장 표시는 dry-run이며 실행 권한이 아니다. 안전 제약 위반 시 해당 카드 중단 및 즉시 보고.
10. 신규 패키지/스키마 변경은 §2에 지정된 예외만 허용한다. 기존 C#/.NET 10/Avalonia/SQLite/FFmpeg 경로와 캐시 호환성 보존. 다른 기술 스택으로의 전면 재작성 금지. 공개 저장소에 실제 영상, 개인 경로, 계정명, 키, 민감한 로그 또는 대형 바이너리 업로드 금지.

## 2. 기존 에이전트의 9개 요청에 대한 결정안

| 요청 | 승인안/제한 |
|---|---|
| 비교 재생 의존성 | LibVLCSharp + Avalonia 호환 Windows 런타임을 우선 후보로 조사/격리 PoC 허용. 공식 패키지 및 버전 호환/재배포 조건/SBOM 검증 후 그 조합에 한해 통합 허용. 다른 라이브러리 임의 도입 금지. 조건 불충족 시 BLOCKED, 기존 UI 유지. |
| Stage 4 연결 | 구현 허용·최우선. 정확 중복 대표 분석, 재사용, 신규/변경 분석 예약. 비정확 후보를 크기/길이로 영구 배제 금지. |
| PDQ 1차 채택 | 공식 구현/라이선스/실측 검증용 선택적 실험 허용. pHash를 현행 기본값으로 유지. 프로덕션 기본 PDQ 전환은 결과 및 ADR 개정안을 사용자 검토 후 별도 승인. |
| UniqueObserved | 검증 단계 추가 허용. 후보 미발견, 저정보, 탐색 상한, 디코딩 실패만으로 고유 판정 금지. 검증 범위와 상대 영상 명시. |
| 부하/soak | 자동화 스크립트, 재개, 단기 부하 허용. 실제 1만/5만 영상 디코딩 및 24h/72h 실행은 디스크·시간 자원 계획과 사용자 승인 필요. 24h 성공을 72h 성공으로 외삽 금지. |
| 물리 타 볼륨/HDD | 사용자 지정 전용 scratch 두 곳에서만 테스트 허용. 미지정/동일 물리 디스크/공간 부족 시 실측 BLOCKED. 실제 원본 볼륨을 자동으로 선택하지 않는다. |
| 1080p+ 영상 | 자체 합성 1080p/1440p(필요 시 2160p) 사용 허용. 원본 방송 사용 금지. 합성 한계를 명시. |
| GATE B 독립 검수 | 구현 에이전트의 자체 승인 금지. 별도 세션의 ChatGPT 등 독립 검토를 요청할 자료 준비. GUI 수동 검증은 사용자 담당. 최종 승인권은 사용자. |
| RGA-002 환경 조치 | 로그/오류코드/프로세스 간섭 진단 및 scratch에서 재현 허용. 백신 예외 추가/보호 해제는 승인하지 않는다. 자동 재시도는 제한·실패 이력 보존. 환경 조치가 필요하면 구체적인 최소 범위 제안만 제출. |

의존성 예외는 위 조합 및 검증된 필요 하위 패키지로 제한한다. 라이선스가 불명확하면 설치/배포하지 않는다. 스키마는 작업 예약/증거/알고리즘 버전/캐시 정합에 필수인 최소 가산 마이그레이션만 허용(기존 DB 백업·이전 버전 fixture·rollback 계획·회귀 필수). 불필요하면 v2 유지. 본 문서 외 범위는 사용자 승인 대상이다.

## 3. 작업 카드 (순차 실행)

### N4-00 — P0: 기준선 정합 및 신규 안전 회귀

- `GATE-B-SUBMISSION.md`, STATUS, README, CP-054~056의 수치와 한계를 대조한다. CP-056 중간 클립 검출과 오프셋 제한, CP-055 재생 미구현/Unknown, CP-054 Quick 실측을 구분한다. 테스트 수 358+4 등 오래된 값을 현 시점 검증 결과로 갱신하되 이전 시점 기록을 소급 변경하지 않는다.
- `CoverageVerifier.cs`의 `TrackVerifier.VerifyTracks(..., IReadOnlyList<TrackPresence>)` 확인: 현재 코드에서 증거 수가 일치하고 Different가 없으면 aggregate Same으로 들어갈 수 있다. **Unknown, OnlyInA, OnlyInB 혼입이 Same/AudioContentVerified=true로 승격되는지 RED 테스트**로 검증한다. 재현되면 모든 대응 트랙이 실제 Same일 때만 완전 검증; Different/OnlyIn은 보존 경고, Unknown/누락/중복 대응은 fail closed. 단일/복수 트랙, 순서 바뀜, 언어 불명, 상충 증거 회귀. `PartialDuplicatePlanner`까지 HOLD/REVIEW 및 잠금 검증. fpcalc 첫 트랙 제한과 별개의 안전 결함으로 기록한다.
- CP-056 최소 8청크(~16초) 가드와 7초 StartOffsetClip 코퍼스 결과의 증거 종류(비주얼/오디오/CROSS 상태)를 실제 로그로 분리한다. 시각 기반 검출 성공을 오디오 검증 성공으로 오인하지 않는다.
- P1-000, INV-01~07 기준선, Category!=Load 전체와 RGA002 단독 실행. 실패 원인 기록. 새 결함을 안전하게 수정할 수 없다면 영향 경로를 차단하고 해당 게이트 보류.
- 완료: 최신 기준선/감사 ID/검증 로그, 오래된 설명 정정, 신규 안전 회귀 통과.

### N4-01 — P0: 스캔 비선형 병목 해결 (AUD-010/AUDIT-003)

대상 후보: `Scanner.cs`, `ExactCandidateFinder.cs`, `Database.cs`, `DatabaseSchema.cs`, `P1016cLoadTests.cs`.

- 먼저 1만/5만 동일 seed 및 유사한 디렉터리 분포의 기존 fixture로 원인을 실측한다. 단계별 시간(열거, stat/identity, SQLite 조회/쓰기, 해시), SQL 실행 횟수, EXPLAIN QUERY PLAN, 트랜잭션 비용, p50/p95, peak working set, I/O를 기록한다.
- 파일당 반복 전체 테이블 조회/N+1, 불필요한 쿼리/정렬, 파일당 commit이 발견되면 인덱스/준비된 명령/제한된 배치/증분 처리를 검토한다. 근거 없이 SQLite 안전성 옵션을 약화하지 않는다. 배치 원자성·취소 시 missing 오판 방지·보호 루트/alias/하드링크 의미 보존.
- 동일 fixture, 동일 환경, cold/warm 구분으로 전후 비교. 목표(제안): 5만 스캔 5분 이하 또는 기존 대비 3배 이상 개선, 파일 수 5배 증가 시 시간 증가 7.5배 이하. 미달이면 원인/대안 보고; 수치 달성을 위해 기능 생략 금지.
- 정확 중복 정답 499/499, 999/999 및 파일 원본 SHA-256 불변(테스트 데이터); 취소/변경/오프라인/접근불가/재스캔 회귀. 실제 시간이 부족하면 동일 규모의 실행 명령과 checkpoint를 남기고 성능 통과로 처리하지 않는다.
- 완료: 비교 CSV/실측 보고, 개선 코드 및 회귀.

### N4-02 — P0: Stage 4 분석 분류·예약 연결

대상: `AnalysisPipeline.cs`, `JobStore.cs`, `ResourceManager.cs`, `VisualFingerprinter.cs`, `AudioFingerprinter.cs`, `FrameHashStore.cs` 및 관련 저장소.

- Stage 3 정확 중복 결과와 Stage 2 메타데이터를 결합해 Stage 5/6 작업 대상을 구성한다. Quick은 인벤토리/정확 중복, Balanced는 보수적 sparse 검색, Deep은 후보 창 정밀 확인과 필요한 추가 탐색. 현재 모드 계약을 확인한 후 변경한다. 길이, 코덱, 해상도, 이름, 비트레이트 차이는 비정확 콘텐츠 탐색의 영구 배제 근거가 아니다.
- 확실한 바이트 동일 그룹만 대표 지문 계산을 공유할 수 있다. 각 파일 경로/버전/보호 정책/복제 수/결정 근거는 별도 유지. 대표 접근 실패/변경 시 검증된 대체본 재선정 또는 HOLD. 정확 중복 캐시/신원/버전 불명확 시 공유 금지.
- 신규/변경/캐시 누락/알고리즘 파라미터 변경의 작업만 예약. 멱등 키에 파일 버전·모달리티·알고리즘/버전·파라미터·청크·필요한 분석 모드 포함. 기존 완전 캐시는 재사용; 불완전/구버전 캐시를 성공으로 처리하지 않는다. DB 트랜잭션 경계 및 lease 만료/재개/취소/실패/중복 worker 동작 검증. 완료 상태는 증거 저장 성공 이후만.
- ResourceManager를 실제 worker 경로에 연결한다. 물리 HDD당 초기 동시 읽기 1, 물리 디스크 매핑 불명확하면 전역 보수적 제한; 서로 다른 HDD도 총 CPU/RAM/디스크 예산 내에서만 병렬. CPU 기본, 기존 검증된 HW decode 조건과 CPU fallback 유지. 초기값은 설정 가능하고 측정에 따라 조정; 무제한 Task 생성 금지.
- 실제 PTS·청크·sparse/dense 분리 유지. 중단 후 작업 상태 복구 및 입력 변경 감지. 완료 지문만 Stage 7에 노출. 미분석·오류·상한 도달은 Unknown으로 기록.
- 진행률을 예약/완료/재사용/실패/취소 및 실제 분모로 제공한다. 작업 범위가 아직 확정되지 않으면 indeterminate 표시. 중복 제거량/완료율을 임의 추정하지 않는다.
- 검증: 정확 중복 100개 대표 1개 분석, 동일 경로 alias, 재인코딩/짧은 클립/분할/완전 무관 영상, 변경 파일, 동일 디스크 2볼륨, cancellation/lease expiry/재시작, 부분 실패, 캐시 무효화. Stage 4 미연결 기준선과 worker invocation/시간/recall 비교. 기존 후보 정답 손실 0건(합성 범위).
- 완료: 실제 CLI와 GUI 분석 경로에서 JobStore/ResourceManager 작동 및 증거 저장/재개 검증.

### N4-03 — P0: UniqueObserved 정밀 불일치 검증

대상: `CoverageVerifier.cs`, `BoundaryPrecisionAnalyzer.cs`, `SpanCoverageWriter.cs`, `SpanSegments.cs`, `PartialDuplicatePlanner.cs`, `AnalysisPipeline.cs`, Timeline UI.

- 기존 4종 Candidate/Verified/UniqueObserved/Unknown의 의미를 확정한다. UniqueObserved는 특정 비교 대상(버전 및 방향)·검사 구간에서 실제 불일치를 관찰한 증거다. **전체 아카이브에서 유일함을 뜻하지 않는다.** 검색 미발견은 증거가 아니다.
- Stage 11 이후 별도 bounded 검증 단계로 후보 경계 앞뒤, 후보 사이 공백, 시작/종료 잘림, 누락·삽입 구간을 정밀 검사한다. 대응 시간축과 실제 PTS를 검증하고 필요 시 다른 유효 정렬 후보를 탐색한다. 오프셋 가설이 불확실하거나 저정보/손상/부분 디코드/트랙 미확인/탐색 제한 시 Unknown 유지. 단순 pHash 해밍 불일치 한 번이나 오디오 하나의 결과로 구간 전체를 고유 판정하지 않는다.
- A/B 방향별 비교 증거(알고리즘 버전, 샘플 PTS, 조사 구간, 상대 버전, 모달리티, 신뢰/제한 사유)를 저장한다. 실제 관측 범위를 넘어 채우지 않는다. 상충 증거는 REVIEW/HOLD이며 충돌을 지우지 않는다. 여러 keeper의 불일치가 다른 keeper에 의한 Verified 보존을 무효로 하는 식의 단순 합산도 금지한다. 구간 합집합/차집합은 실제 길이 안에서 계산하고 표시 상태의 중복 합산 금지.
- 테스트: A 앞/뒤 추가, 중간 광고 제거, 시작 오프셋, 동일 화면+다른 음성, 동일 음성+다른 영상, 1~2초 삽입, 무음, 반복 장면, A-B-C 간접 유사, 다른 keeper가 동일 구간 보유, 디코딩 실패, 미분석 공백, 경계 오차. 정답 외 고유 승격 0건(평가 corpus 범위), Unknown 누수 0건, 위험한 격리 권장 0건.
- UI/CLI에서 `고유 확인(비교 대상 기준)`, `검증된 일치`, `일치 후보`, `미분석/판정 불가`를 분리하고 근거/범위 표시. 집합 전체를 비교하지 않았다면 전역 고유라고 표시하지 않는다.
- 완료: 파이프라인에서 실제 UniqueObserved가 생성되는 종단 사례 및 실패 사례, 안전 회귀.

### N4-04 — P1: 대규모 검색·정렬·오디오 오프셋 보강

- `FingerprintCandidateSearcher`, `CandidateIndex`, `VisualHitMatcher`, `SpanAligner`, `CrossValidator` 분석. Stage 9 O(N·M) 전수 비교를 시간 창/해밍 인덱스/제한된 후보 검증으로 줄이는 방법을 실측 비교한다. top-K/overflow/시간 예산으로 누락 가능하면 명시하고 Unknown 유지. brute-force oracle 소규모 비교로 정답 보존 확인.
- 1천/1만/10만 히트, 10만/100만/1000만 지문(자원 상한 내) 단계별로 시간, p50/p95/p99, peak RAM, recall, overflow, hot key 및 재시작/증분 성능. 무작위·반복 화면·검정 화면·편향 분포 포함. 실행 불가 규모는 BLOCKED.
- 오디오 ±64청크 고정 범위를 장시간 녹화/중간 클립에 맞게 coarse-to-fine/랜드마크 후보 등으로 평가. 최소 overlap, 저정보, 반복 음악 가드 유지. 짧은 클립이 가드 미달일 때는 오디오 Unknown으로 남기고 영상 후보와 별도 보고. 오프셋 확장에 따른 비용, 정답 오프셋 오차, 우연 일치율을 실측.
- fpcalc 첫 트랙 제한: FFmpeg의 명시적 트랙 선택 및 실제 추출 경로를 검증하고 트랙별 지문/버전/시간 대응을 연결한다. 언어/인덱스/트랙 순서만으로 동일 콘텐츠 확정 금지. 지원 불가 트랙 Unknown, 다른 오디오/자막은 보존 우선. 자막 내용은 검증 경로가 없다면 미검증이라고 명시한다.
- 완료: 기존 corpus 및 신규 장시간·다중 트랙 corpus에서 오탐/미탐 변화와 비용 기록, 성능 제한 노출.

### N4-05 — P1: PDQ 실험 및 ADR 재결정 자료

- `ADR-0003`은 1차 PDQ 선택을 기록하지만 `VisualFingerprinter`는 현재 64-bit pHash, `pdq-review.md`는 빌드·실측 실패로 보류 상태다. pHash를 기본으로 유지하고 문서에 설계 결정/실제 기본값/실험 상태를 구분한다.
- 공식 Meta PDQ 소스의 정확한 버전/커밋, LICENSE, Windows x64 빌드 조건, C# 포팅/네이티브 DLL/프로세스 어댑터 장단점 및 재배포 의무를 확인한다. C# 포팅이면 공식 구현 golden vector와 비트 순서/색 변환/품질 점수 정합 검증. 공식 구현 확보 실패 시 자체 유사 알고리즘을 PDQ로 이름 붙이지 않는다.
- 기존 저장소를 오염시키지 않는 실험 경로에서 알고리즘 독립 캐시/인덱스(256bit와 64bit 구분), 버전/파라미터 키, pHash fallback를 설계한다. 모든 운영 기본값은 기존 pHash. PDQ와 pHash의 threshold를 동일 숫자로 적용하지 않는다.
- 동일 corpus, sampling, 하드웨어, 디코딩 경로에서 후보 recall/precision, FP/FN, CPU 시간, 지문/인덱스 크기, peak RAM, 질의 지연을 비교. crop, overlay, resize, 재인코딩, 프레임 변화, static/low-info 및 동음이영상 포함. 튜닝/검증 데이터 분리.
- 결과가 좋더라도 기본값 자동 전환 금지. ADR-0003 개정안 및 채택/보조/보류 권고와 라이선스 증빙 제출. 실측 미수행이면 보류.

### N4-06 — P1: 비교 재생 및 검토 중심 GUI

- 기존 `ComparePreviewViewModel`, `TimelineViewModel`, `MainWindow.axaml`, `Archive.Desktop.csproj` 구조와 4a9ce78 UI 개선 유지. 먼저 LibVLCSharp/Avalonia/Windows runtime 호환 PoC를 별도 테스트로 확인한다. 버전 pin, LGPL 등 실제 LICENSE 및 플러그인/코덱/재배포 의무 검토, THIRD_PARTY_NOTICES/SBOM 갱신. 추가 의존성 또는 라이선스 문제는 BLOCKED 처리.
- A/B 두 플레이어, 동기화 켜기/끄기, 재생/일시정지/seek, 프레임 시간과 match span 기반 매핑. 다른 세그먼트/공백/드리프트/seek 실패에서 강제 동기화 금지. 매핑 불가능 상태 표시, 경계 이동 시 정확한 seek. 동기 오차 측정 및 표시. 기본 오디오 한쪽만 재생, 볼륨/음소거 선택. 플레이어 종료/파일 교체/취소 때 핸들·native 메모리 해제.
- 파일 리스트/그룹에서 비교 쌍 선택, 해상도·길이·용량·코덱·오디오/자막 트랙·품질 근거·예상 확보 가능 용량(권장 후보 기준, 중복 합산 금지) 표시. 타임라인 구간 클릭으로 비교 시각 이동. 색상만으로 의미 전달 금지, 한글 레이블/범례, 쉬운 판정 사유, Unknown 및 REVIEW/HOLD 강조. 기존 어두운 테마 유지.
- 오류 안내/재생 실패 대안/취소/작업 상태 연결. 비동기 처리 및 UI 스레드 블로킹 방지. 외부 URL/실제 원본 경로 테스트 금지. 기존 읽기 전용 잠금 유지. 파일 변경 명령·삭제 버튼 추가 금지.
- 검증: VM/매핑/상태 전환 테스트, 합성 영상 실제 재생과 탐색, 다양한 화면 크기/키보드 접근, 플레이어 반복 개폐 메모리/핸들, 오디오 이중 출력 방지, 앱 시작 및 수동 검증 절차. 앱 12초 생존만으로 GUI 기능 검증 통과 처리 금지.

### N4-07 — P1: 실해상도 품질 측정 보강

- 자체 합성 1080p/1440p, 필요 시 2160p, 30/60fps 및 VFR, H.264/HEVC/AV1(사용 가능 코덱만), 리사이즈/저비트레이트/업스케일/프레임 드롭/블러/블록/텍스트·게임 유사 장면/오디오 클리핑 등을 재현 가능한 seed와 생성 스크립트로 만든다. 대형 영상은 로컬 scratch 생성, Git에 넣지 않는다.
- `QualityMeasurer`, `QualityMetrics`, `TrackQualityComparer`에서 기준본과 평가본 정렬, 해상도/색공간/프레임레이트 정규화, VMAF 모델 및 버전 기록. VMAF는 참조 비교 지표이며 참조가 진짜 고품질 원본인지 모를 때 절대 품질 순위/원본 단정 금지. 160×90 결과를 1080p 검증으로 사용하지 않는다.
- 낮은 해상도 업스케일과 진짜 고해상도, 재인코딩/오디오 품질, 긴 영상의 일부 손상·고유 구간 차이를 구분. 10초 상한 샘플을 다구간/대표 샘플로 평가하되 분석 범위 표시. 비용과 정확도 비교, 임계값은 튜닝 데이터와 검증 데이터 분리. VMAF/PSNR/블록·블러 등은 각각의 한계 명시; Unknown 차원을 자동 보존 판단 근거로 사용하지 않는다.
- 완료: 실측 CSV, corpus 생성 절차, 모델/파라미터, 오차/한계, false keeper preference 사례 및 REVIEW 처리.

### N4-08 — P1: RGA-002·RGA-006·RGA-007 환경 검증

- RGA-002 rename PoC 간헐 실패의 실제 Win32 오류, 파일/핸들 상태, 실행 부하 및 간섭 관측을 기록한다. 백신 원인 가설은 확인 전 추정. 단독 반복 20회, 일반 회귀 중 반복/경쟁 테스트(초기 목표 각 20회, 가능 범위 명시). 실패 원인을 재시도로 숨기지 않는다. OS 보호 설정을 수정하지 않는다. 안전한 handle identity/rename 실패 시 경로 기반 이동으로 자동 우회하지 않는다.
- RGA-006은 기존 fault injection과 실제 프로세스 kill을 구분. 전용 scratch에서 PREPARED, RENAME_INTENT, RENAMED, VERIFIED_DEST, COMMITTED 경계에서 테스트 worker 강제 종료 후 DB 재오픈/ReconcileAll. DB busy/disk full(안전한 테스트 환경)/write failure와 중단, 원본·목적지 SHA-256 및 상태 정합성 검증. 강제 종료는 해당 테스트 프로세스만 대상으로 한다.
- RGA-007은 사용자가 제공한 서로 다른 실제 볼륨 scratch 2곳에서만 실행한다. 물리 디스크가 별도인지 확인하고 결과에 기록. 실제 교차 볼륨 복사 검증/해시 불일치/취소/용량 부족/목적지 충돌/오프라인 및 재연결/partial/복구 시나리오. 물리 볼륨 분리 시험은 사용자 동의·안전한 테스트 매체에서만. resolver 주입 테스트는 SIMULATED. 실제 파일 이동 검증은 내부 테스트 하네스에 한하며 Desktop/CLI 잠금 해제 금지.
- 완료: 실측/시뮬레이션/미검증 구분, RGA 항목별 결함 상태와 게이트 보류 사유. 환경 미제공이면 자료 준비 후 BLOCKED 기록하고 다음 독립 카드 진행.

### N4-09 — P1: 전체 분석 부하·장시간 검증 체계

- Quick 인벤토리와 콘텐츠 전체 분석, 캐시 재실행을 서로 다른 시험으로 명시. 100 → 1,000 → 10,000 → 50,000 파일 규모로 확장. 영상의 실제 길이/코덱/중복률/총바이트·지문 수·파일 생성 비용 기록. 수천 개의 동일 작은 fixture 복사 시험을 수만 개 장시간 영상 전체 분석 실측으로 포장하지 않는다.
- N4-01/02 구현 뒤 Stage 4 예약 수, 실제 FFmpeg/fpcalc 호출 수, 캐시 hit/miss, 처리량(파일/시간, 영상 시간/벽시계 시간), RAM/CPU/I/O, DB 크기, temp 용량, open handles, 오류/재시도/queue depth를 CSV로 수집한다. HDD 물리별 제한 검증. 동일 모드/fixture 전후 비교.
- Ryzen 5 5600X / RAM 64GB / RX 7600 8GB / Windows 11 / 다중 HDD 환경(사용자 기존 환경 정보, 실행 시 재확인)을 기준으로 자원 설정 제안. 초기 가드 예시: 물리 HDD당 분석 읽기 1, 전체 디코더 2, 사용 가능 RAM 8GB 이하 신규 작업 중지, scratch 여유 10GB 또는 해당 볼륨 10% 중 큰 값 이하 신규 작업 중지. 실측에 따라 보수 조정. 전체 시스템/다른 작업이 우선이며 사용자 확인 전 장시간/대형 실행 금지.
- 기존 `benchmarks/run_soak_24h.ps1` 확인 후 공통 24h/72h runner를 보강한다. 30~60분 smoke를 선행, 사용자 승인 후 실제 장시간 실행. 재개/취소, watchdog, 로그 rotation, 자원 상한, 디스크 공간 guard, checkpoint, 비정상 종료 후 재시작. 반복 작업만으로 시간을 채우지 말고 cold/warm/변경/오류/재개/다중 HDD 등의 시험 단계와 실제 처리량 기록. 메모리 증가·핸들 누수·DB 오류·파일 해시 변경 검증.
- 시간/장비 제약으로 미실행이면 실행 커맨드, 필요한 전용 경로/용량, 예상 부하 산정 근거 및 결과 저장 위치를 제출. 장시간 검증은 증거가 있을 때만 PASS. 원본 사용 금지.

### N4-10 — P0(최종 단계): 통합 검수 패키지 및 GATE 재정의

- N4-00~09 카드별 PASS/FAIL/BLOCKED/NOT_RUN/IN_PROGRESS와 근거를 정리. 독립 검토 시점의 HEAD(미커밋이면 diff/파일 목록/해시), 시험별 명령·exit code·결과·환경을 고정한다. `GATE-B-SUBMISSION.md`를 현재 상태로 갱신하고 AUDIT-004 연결. PRD/next3의 기존 10개 GATE B 조건과 추가된 기준을 구분한다.
- GATE B 기존 조건 #4는 고유/Unknown 타입 존재만으로 충족되지 않는다. 종단 불일치 검증·Unknown 보존과 수동 GUI는 증거 필요. 비교 재생/Stage 4/대규모 품질/부하의 미완료 사항은 범위·영향을 명시한다. 실행하지 않은 전체 테스트/실사용을 PASS로 기록하지 않는다.
- 사용자 수동 확인용 fixture와 실행 절차: 앱 실행 → scratch 폴더 추가 → Quick/표준/정밀 분석 → 취소/재개 → 결과 그룹/한글 근거 → A/B 재생·타임라인 → Unknown/고유 확인 → 실제 원본 변경 명령 없는지 확인. 체크리스트 및 오류 기록 양식 제공.
- 독립 검수자는 구현 에이전트와 분리된 ChatGPT 세션 등으로 제안한다. 구현 에이전트가 스스로 승인하거나 별도 검수를 가장하지 않는다. 검수자는 코드, 안전 테스트, 재현 로그, 수동 테스트, 알려진 한계를 검토해 PASS/FAIL/BLOCKED를 권고하고 사용자가 승인한다.
- GATE B 통과 이후에도 파일 변경 잠금 유지. GATE A 재검수(RGA 실제 환경 검증 및 파일 변경 안전성), GATE C(최종 통합·라이선스·배포)를 별도 지시로 수행. P2/AUD-017~018 및 마스터 PRD 미완료 요구를 삭제하지 않는다. 이번 지시만으로 실제 격리·이동·복구 활성화 금지.

## 4. 실행 순서와 세션 중단 정책

기본 순서: N4-00 → N4-01 → N4-02 → N4-03 → N4-04 → N4-05 → N4-06 → N4-07 → N4-08 → N4-09 → N4-10.

첫 세션은 N4-00~03을 우선 수행하되 시간/할당량 부족 시 카드 경계에서 중단한다. N4-01/02 성능 실측 중 자원 승인이 필요하면 작은 재현과 구현/테스트는 끝내고 실측 상태를 BLOCKED로 분리한다. 안전 기준 미충족 시 후속 카드에서 안전 제약을 완화하지 않는다. 외부 패키지/장비/사용자 수동 검증으로 막힌 작업 때문에 독립적으로 가능한 개발까지 전부 멈추지 않는다. 24h/72h 작업과 대규모 실물 테스트는 명령·예산·경로를 마련하고 사용자에게 별도 실행 승인을 요청한다.

## 5. 종료 보고 양식

```text
기준 브랜치 / 시작 HEAD / 종료 HEAD:
작업 트리 및 미커밋 변경:
카드 ID / 상태 / 변경 파일 / 요구사항 근거:
RED 재현 결과 / GREEN 결과:
회귀 테스트 (통과/실패/skip/미실행, 필터, exit code):
성능 (기준선/개선 후, dataset/환경, 시간/RAM/IO, 정답률):
안전성 (FileMutationGate/INV-01~07/해시 불변):
실제 검증 vs 시뮬레이션 vs 미검증:
신규 의존성/라이선스/SBOM/스키마 변경:
GATE B/A/C 상태와 근거:
사용자 승인 또는 환경 제공 필요 사항:
정확한 다음 카드/단계/실행 명령:
```

## 6. 검토에 사용한 원격 자료 (확인 HEAD 기준)

- [HEAD cfa0635](https://github.com/Solotcher/video-archive-guardian/commit/cfa0635e1108b4d8269bc3d7a5468b4259c14366)
- [STATUS](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/STATUS.md), [next3](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/next3.md), [AUDIT-003](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/audit/AUDIT-003.md)
- [CP-054](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/checkpoints/CP-054-gateb-resume.md), [CP-055](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/checkpoints/CP-055-timeline-ui.md), [CP-056](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/checkpoints/CP-056-offset-search.md)
- [GATE B 제출문서](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/gate/GATE-B-SUBMISSION.md), [ADR-0003](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/adr/ADR-0003-fingerprint-alignment.md), [PDQ 검토](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/docs/research/pdq-review.md)
- [AnalysisPipeline](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/src/Archive.Application/AnalysisPipeline.cs), [CoverageVerifier/TrackVerifier](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/src/Archive.Application/CoverageVerifier.cs), [VisualFingerprinter](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/src/Archive.Application/VisualFingerprinter.cs), [JobStore](https://github.com/Solotcher/video-archive-guardian/blob/cfa0635e1108b4d8269bc3d7a5468b4259c14366/src/Archive.Storage/JobStore.cs)

검토 한계: 저장소의 문서·관련 소스 검토에 기반한 계획이며 전체 소스 독립 감사, Windows 실기 실행, 외부 패키지 호환/라이선스 확정은 수행하지 않았다. 성능 목표/초기 자원 가드/자동 푸시 금지/PDQ 전환 보류/검수자 배정은 이번 지시서의 제안이다. 사용자 실행 지시가 있어야 제한된 개발 승인이 성립한다.
