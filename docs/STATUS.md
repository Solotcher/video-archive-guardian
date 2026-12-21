# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: P1/next4 (4차 지시서 v4.0 — N4-00~02·04(멀티트랙+100만 실측)·07·08(수정·재검증 PASS)·09(smoke)·10 완료, N4-03 부분·중간 삽입 BLOCKED, N4-05/06 잔여)
active_task: 푸시 승인 대기 → 승인 후 §3 FFmpeg/libvmaf 대조 실험·§4 지문 p50/95/99·RGA-006
state: RGA-002 결함 수정 완료(FILE_RENAME_INFO.FileName NUL 종결 누락 → 1,020회 재검증 결함 0건) + §3 libvmaf 빌드 비교(모델 한계 확정) + §4 p50/95/99·증분·oracle recall 실측 완료 — CP-064
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-064 (RGA-002 수정·재검증 PASS — HEAD cad9d30 푸시 완료, 후속 커밋 8d5c576 로컬만·푸시 승인 대기)
last_completed_task: RGA-002 — 근본 원인 FILE_RENAME_INFO.FileName NUL 종결 누락(MSDN FileName="NUL-terminated" 근거·최소 재현으로 제품 코드 문제 확정 — OS 문제 아님, 백신 가설 폐기). 수정(NUL 종결 2바이트 추가·bool MarshalAs 명시) 후 20회·100회(한글·영문·특수문자·180자·.MKV)·1,000회 실측 결함 0건 — 이름 정확·신원 보존·SHA-256 불변·원본 부재/목적지 존재. 이전: 로컬 커밋 3건 승인(3602c8a N4-07·56eac10 N4-04·50d2428 N4-08)
changed_files(RGA-002 수정분, 미커밋): src/Archive.Application/NativeFileId.cs(NUL 종결+MarshalAs), tests/Unit/N408Rga002RepeatTests.cs(100회·1000회·파일명 변형·SHA-256 확대+하네스 정정), docs/research/N408-rga002-observations.md(수정·재검증 기록), docs/checkpoints/CP-064(신규), docs/STATUS.md
contracts_or_ADR_changes: DB 스키마 v2 유지. 신규 의존성 없음
commands_run_and_exit_codes:
  - dotnet test (Category!=Load) → **406 통과/0 실패/1 skip/407, exit 0 — 실패 0건 복귀**
  - dotnet test RGA002 단독 → 7/7, exit 0
  - N408 20회·100회·1,000회 실측 → 결함 0건(이름 손상·신원·SHA-256·원본/목적지 전 항목)
  - git commit/push → 로컬 커밋 3건 완료(50d2428), 수정분 미커밋 — **푸시 승인 대기**
tests_passed / failed / not_run: 전체 406/407(0 실패)·RGA002 7/7·N407 8/8·검색 회귀 15/15·N404 Load 4케이스 / 0 / 1000만 지문·RGA-006(전용 scratch 승인됨)·RGA-007(타 볼륨 경로 대기) BLOCKED
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite, fpcalc 1.6.2(동봉), ffmpeg 9.0.1 gyan full(libvmaf v0.6.1 — 결함 실측·대조 실험 예정) - repo 고정
safety_invariants_verified: P1-000 파일 변경 잠금 유지(Stage 13 읽기 전용 dry-run), INV-01~07 유지, 품질 우위는 Unknown 차원으로 판정 근거 미사용(GA-007), 실제 방송 원본 미접근(합성 코퍼스·scratch만), rename 실패 시 원본 잔존·재시도/백신 비활성화/조건 완화 미사용
known_risks_or_blockers: libvmaf v0.6.1 모델 한계(블러·업스케일 쌍 100 포화 — **빌드 무관 확정**: BtbN 비교 소수점 일치) → VmafIsDefect fail closed 유지, **빌드 교체로 해결 불가 — 상류(libvmaf) 대응 여부 별도**, VMAF 절대 임계 금지 확정(진짜 1440p도 40.86), VFR fps 정규화 시간축 어긋남, 지문 LSH recall 20.8%(bands 8·width 8 이론 17~28% 일치 — 누락 쌍 Unknown 유지가 안전장치), 지문 검색 비선형(100만 145.6s — width·bands 재설계는 ADR 후속), 증분 갱신 최적화 부재(전체 재구축 1.5s/1만+5천 지문 — 후속 과제), 1000만 지문은 중간 규모·자원 예산 검증 후, **RGA-006 구현 후속(worker 프로세스 분리·5경계 — SafeExecutor phase 경계 확인 완료)**, RGA-007 타 볼륨 경로 사용자 지정 대기, N4-03 중간 삽입 BLOCKED(Stage 8/9 설계 변경 사용자 결정 대기 — CP-060), PDQ 채택 보류, fpcalc 멀티트랙 첫 트랙만, 오디오 오프셋 64청크 상한(CP-056), Stage 4 스케줄러 순차(N4-09 후속), 장시간 Soak은 실행 승인 대기
resume_from_exact_step: RGA-006 구현 — tools/Rga006Worker 콘솔 프로젝트(인자: db/root/quarantine/phase — 격리 실행 후 phase 도달 시 Environment.Exit(42)), 부모 테스트가 종료 코드 확인→DB 재오픈→ReconcileAll→정합성(SHA-256·신원·원본/목적지 상태) 검증, 경계 RENAME_INTENT·RENAMED부터. 이후 LSH 재설계 실험(recall 유지형) → N4-03 결정(옵션 (a)) → N4-05/06 → N4-09 Soak(승인) → N4-10 통합
next_task: RGA-006 구현(설계 완료 — CP-064 §다음) → LSH 재설계 실험 → N4-03 결정 대기 항목 → N4-10 통합

## Phase 0 진행 현황

| 작업 | 내용 | 상태 |
|---|---|---|
| TASK-000 | 저장소 초기화·문서 구조·PRD 등록·위험 register·의존성 후보표 | 완료 (커밋 64bbe9e) |
| TASK-001 | PRD 분석: 요구사항·불변조건·Phase 0 검증 항목 매핑 | 완료 |
| TASK-002 | 오픈소스 검증: VDF/Czkawka/Similario/PDQ/Chromaprint 릴리스·라이선스·재사용 | 완료 |
| TASK-003 | FFmpeg CPU vs RX 7600 D3D11VA 디코딩 경로 검증 | 완료 (합성 데이터 실측) |
| TASK-004 | 지문·부분 중복·대용량 인덱싱 타당성 검토 | 완료 |
| TASK-005 | ADR 작성 (재사용·언어/GUI·지문·인덱스·배포·라이선스) | 완료 (제안 상태, 승인 대기) |
| TASK-006 | Phase 0 종합 보고서 + 사용자 승인 요청 | 완료 — **승인 대기** |

## 안전 제약 (모든 작업에 적용)

- 실제 방송 원본 영상의 수정·이동·삭제 금지. 모든 검증은 합성 데이터 또는 별도 사본으로만 수행.
- Phase 0에서는 프로그램 구현 금지. 기술 검증용 최소 PoC만 별도 구분.
- 서브에이전트 동시 실행 최대 1개. HTTP 429 시 제한된 지수 백오프, 실패 작업을 완료 처리하지 않음.
- Phase 0 보고 및 사용자 승인 전까지 다음 단계 진행 금지.
