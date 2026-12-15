# Video Archive Guardian — 작업 상태 (STATUS)

> 이 파일은 세션 재개의 단일 진실 원천이다. 매 작업 완료 시 갱신한다. (PRD §20.4 템플릿)
> 원격 저장소: GitHub `video-archive-guardian` (Public) — 주소는 최종 보고 및 `git remote -v`로 확인.
> 주의: 커밋 해시는 공개 전 히스토리 익명화(filter-branch)로 일부 갱신됨 — TASK-003 이후 커밋 해시는 이전 보고와 다르다.

```text
project_prd_version: 1.0
phase: GATE-A-RESUBMIT (감사 보완 v2 — GA-001~009 전체 완료)
active_task: 없음 — GATE A 재검수 제출 완료, 사용자·독립 감사자 검토 대기
state: HOLD (검토 전 AUD-010~018 및 P1 진입 금지 — next2.md §10/§12)
branch: main
base_commit: 64bbe9e (TASK-000 초기 커밋)
checkpoint_commit: CP-040 (GA-009 + GATE A 재검수 제출)
last_completed_task: GA-009 — 전체 회귀 250/250(건너뜀 0, 3회 연속), 테스트 임시 폴더 공유 상위 재귀 삭제 제거(TestTemp.RemoveOwn 20개 파일), 마이그레이션 멱등 실측(Ga009HygieneTests), 테스트 수정 이력 검토(GATE-A-RESUBMIT.md §4), GATE A 재검수 문서 작성(docs/audit/GATE-A-RESUBMIT.md)
changed_files: tests/Unit/TestTemp.cs(신규), tests/Unit/Ga009HygieneTests.cs(신규), tests/Unit/*.cs(Dispose 정리 20개), docs/audit/GATE-A-RESUBMIT.md(신규), docs/audit/AUDIT-002.md, docs/STATUS.md
contracts_or_ADR_changes: DB 스키마 v2(plans.destination_root, operations.related_op_id, ux_operations_item) — 마이그레이션 멱등 검증 완료
commands_run_and_exit_codes:
  - dotnet test → 성공(250/250, 건너뜀 0)
  - git commit/push → 성공(main = origin/main)
tests_passed / failed / not_run: 250 / 0 / 0 (dotnet test 실측)
fixture_and_dependency_versions: .NET 10, xUnit, Microsoft.Data.Sqlite — repo 고정
safety_invariants_verified: INV-01~07 유지(콘텐츠 후보 자동 격리 분리·보호 루트·Unknown 보존·저널 선행·overwrite 금지·원자적 예약· keeper 의존) — GA-001~008 테스트로 실측
known_risks_or_blockers: 미검증 — 24h soak, clean VM, 프로세스 강제 종료 실측(Kill), 교차 볼륨 복구 복사 경로·오프라인 볼륨(단일 볼륨 한계), MinCopies 변경 개별 테스트. 보류 — 정밀 검증(L6) 구현, 승인 만료 TTL 설정화. 상세: docs/audit/GATE-A-RESUBMIT.md §10
resume_from_exact_step: GATE A 재검수 응답 대기 — 승인 시 다음 단계(2차 감사 후속 또는 Phase 진행)는 사용자 지시에 따름
next_task: 없음(작업 중단) — 검토 전 AUD-010~018/P1 진입 금지
```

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
