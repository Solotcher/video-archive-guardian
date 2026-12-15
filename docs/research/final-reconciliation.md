# PRD 요구사항 ↔ 조사 결과 최종 대조 (공개 전 확정판)

- 일시: 2026-12-15 | 대상: PRD v1.0 부록 A 요구사항 추적표, §16 Phase 0 Gate, §20.2 T000~T010
- 이 문서는 GitHub 공개 전, Phase 0 산출물과 PRD 요구사항의 대응을 확정한다.

## 1. Phase 0 Gate 대조 (PRD-analysis §6 기준)

| Gate 조건 | 대응 산출물 | 판정 |
|---|---|---|
| 기존 도구 태그/릴리스·라이선스·기능 고정 | `opensource-survey.md` (LICENSE·README·소스 원문 인용) | 충족 |
| 재사용 Gate 평가 | `opensource-survey.md` §2~3 + ADR-0001 | 충족 |
| FFmpeg CPU/D3D11VA 절차·측정 | `ffmpeg-decode-paths.md` + `benchmarks/run_decode_bench.ps1` + results (합성 데이터 실측) | 충족 |
| ADR 작성(근거·대안·fallback) | `docs/adr/ADR-0001~0005` — **사용자 승인 수락 (2026-12-15)** | 충족 |
| 확인/미검증/위험 구분 보고서 | `phase0-report.md` + `risk-register.md` (R-01~R-13) | 충족 |
| 금지 사항 준수(구현 착수·원본 접근 없음) | 원본 영상 무접촉, 합성 데이터만 사용. T010은 **승인 후** 사용자가 선택한 착수 범위 | 충족 |

## 2. PRD 요구사항 ↔ 기술 선정 근거 대조 (부록 A 관점)

| PRD 요구 | 선정·검증 결과 | 근거 문서 |
|---|---|---|
| 완전 동일·재인코딩·코덱 차이 (§6~7) | PDQ 1차 + pHash 보조, Chromaprint raw, CPU 기본 디코딩 | ADR-0003, fingerprint-indexing.md |
| 부분·분할·누락·고유 구간 (§8) | VAG 자체 시간 정렬(offset 투표→RANSAC→piecewise) — vPDQ 의존성 제거 | ADR-0003, R-13 |
| 음질·화질·업스케일·충돌 (§9~10) | VMAF(로컬 빌드 libvmaf 활성 확인) 후보, 무참조는 P2 | phase0-report §5 |
| 보존 추천/자동 안전/사용자 검토 (§10,14) | 구현 대기 (T021, T030~) — Phase 0에서는 INV 필터만 확정 | PRD-analysis §2 |
| 리소스·다중 HDD·GPU (§11) | D3D11VA는 HEVC 연속 한정 보조(실측 1.39~1.50×), CPU 기본 | ffmpeg-decode-paths.md |
| DB·캐시·증분·재개 (§12) | SQLite WAL + segment blob + C# 역색인 — ADR-0004 (구현 대기) | ADR-0004 |
| UI·재생·타임라인·검색 (§13) | Avalonia MIT (구현 대기 T060) | ADR-0002 |
| 드라이런·격리·복구·무결성 (§14) | 구현 대기 — 설계는 PRD §14 그대로 | — |
| 테스트·오탐/미탐 (§17~18) | Domain 단위 테스트 15개 통과, 정답셋은 Phase 1+ | T010, CP-008 |
| 라이선스·무료 배포 (§19) | THIRD_PARTY_NOTICES.md — 재배포 조건 검토 완료 | THIRD_PARTY_NOTICES.md, ADR-0005 |
| AI 작업 상태·체크포인트 (§20) | STATUS.md + checkpoints CP-000~008, 모듈별 커밋 관리 확립 | checkpoints/ |

## 3. T000~T010 작업 대조 (PRD §20.2)

| PRD 작업 | 상태 | 증거 |
|---|---|---|
| T000 문서 저장·위험 register·dependency 후보표 | 완료 | CP-000, risk-register.md |
| T001 VDF/Czkawka/Similario 읽기 전용 비교·라이선스 | 완료 | opensource-survey.md (CP-002) |
| T002 FFmpeg CPU/D3D11VA·PDQ·Chromaprint PoC | 완료(디코딩 실측) — PDQ/Chromaprint 어댑터 PoC는 Phase 1+ (T041 전제) | ffmpeg-decode-paths.md (CP-003) |
| T003 ADR 작성 | 완료 + 사용자 승인 | docs/adr/ (CP-005) |
| T010 Domain | 골격 완료 — interval·identity 타입 + 테스트 15개 통과 | CP-008 |

## 4. 미해결 사항 (공개 시점 기준, Phase 1+ 이관)

1. **미검증 가정**: PDQ 해밍 임계값의 방송 도메인 교정, Chromaprint 대사·무음 판별력, Similario 어댑터 recall/offset, 경계 정밀도 — 합성 변형 셋 측정 필요 (phase0-report §3)
2. **미실측**: 4K·10bit·4:2:2·실제 방송 TS 디코딩, 10k~50k 인덱스 규모, 다중 HDD 스케줄링
3. **도구 확보**: fpcalc v1.6.2 (FFmpeg 기반 LGPL 빌드) — SHA-256 고정 필요
4. **위험(열림)**: R-01(희소 샘플링 미탐), R-02(정적 화면 오탐), R-04(FFmpeg 배포 빌드 확정), R-06(인덱스 규모), R-07(Windows FS 특수성), R-08(TS 시간축), R-11(Similario 성숙도), R-12(Chromaprint 도메인) — risk-register.md 참조
5. **구현 대기**: T011 이후 전체 (SQLite schema, Scanner, ExactHash, SafeExecutor, UI 등)
6. PRD §20.3.4에 따라 향후 신규 dependency·network·AGPL/GPL 결합·원본 변형·영구 삭제 API는 별도 승인 필요

## 5. 공개물 익명화 검사 결과

- 절대 경로: 히스토리 전체에서 `C:\Users\...` 제거 완료 (`<REPO>`/`<LOCALAPPDATA>` 치환, filter-branch 재작성)
- 개인정보·인증 정보: 없음 (커밋 작성자는 `VAG Agent <vag-agent@local>`)
- 실제 방송 자료·분석 캐시: 미포함 (합성 데이터만, `benchmarks/data/`·`logs/`는 .gitignore)
