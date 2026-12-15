# 의존성 후보표 (초기판 — TASK-000)

- 기준: PRD v1.0 §4 기술 스택 선정
- **TASK-002 (2026-12-15)에서 오픈소스 후보들의 릴리스·라이선스를 저장소 원문으로 확인 완료.** 상세: `opensource-survey.md`
- 검증 상태: `미검증` → `문서 확인` → `PoC 확인` → `고정`

| 후보 | 역할 | 확인된 라이선스 | 확인된 릴리스/상태 | 검증 상태 | 담당 작업 |
|---|---|---|---|---|---|
| .NET 10 | 앱 런타임 (LTS, 2028-11-14 지원 종료) | MIT | PRD 기록 (미확인) | 미검증 | TASK-005 ADR |
| Avalonia | GUI 프레임워크 | MIT (기본) | PRD 기록 (미확인) | 미검증 | TASK-005 ADR |
| FFmpeg / ffprobe | 영상 입출력 (외부 실행 파일, 버전·해시 고정) | 빌드별 상이 — **로컬 9.0.1 gyan.dev full = GPL v3** | 9.0.1 로컬 설치 확인 | 문서 확인 | TASK-003 (D3D11VA 실측) |
| PDQ (Meta ThreatExchange) | 영상 프레임 지문 | **BSD-3-Clause** (CImg.h 예외) | **릴리스 없음, rolling main** — 채택 시 커밋 SHA 고정 필수 | 문서 확인 | TASK-004 |
| vPDQ | 클립/구간 매칭 | BSD-3-Clause | **Python 바인딩 Windows 미지원** → C++ 직접 빌드 또는 VAG 자체 시간 정렬로 대체 | 문서 확인 (경로 제한) | TASK-004 |
| TMK+PDQF | 전체 영상 고정 지문 | BSD-3-Clause | 클립 매칭 부적합(공식 비교표) → 동일 길이 보조로만 | 문서 확인 | TASK-004 |
| Chromaprint (+fpcalc) | 오디오 지문 | **LGPL 2.1** (소스 MIT + FFmpeg 부분; FFTW3 빌드 시 GPL → FFmpeg 기반 빌드만 사용) | **v1.6.2 (2026-10-15)**; fpcalc `-raw` 존재, `-length` 기본 120초, 완전 오프라인 | 문서 확인 | TASK-004 / T002 PoC |
| audfprint | 오디오 랜드마크 매칭 | **MIT** (원문 확인 2026-12-15, Dan Ellis/Columbia/Google) | Python 구현, 유지보수 낮음 — 알고리즘 참조로 활용 | 문서 확인 (우선순위 낮음) | TASK-004 |
| SQLite + Microsoft.Data.Sqlite | 메타데이터·증거 저장 | SQLite public domain / MIT | PRD 기록 (미확인) | 미검증 | TASK-005 ADR |
| FAISS (CPU binary index) | 대용량 후보 인덱스 (선택) | MIT | PRD 기록 (미확인) | 미검증 | TASK-004 |
| VMAF (FFmpeg 통합) | 참조 품질 평가 | BSD+Patent | **로컬 ffmpeg 9.0.1에 libvmaf 활성 확인** | 문서 확인 | TASK-004 |
| libmpv | 미디어 재생 (후속 검토) | mpv GPL-2+ / libmpv LGPL 빌드 가능 | PRD 기록 (미확인) | 미검증 (보류 P2) | — |
| xUnit (또는 동급) | 테스트 프레임워크 | Apache-2.0 | PRD 기록 (미확인) | 미검증 | 구현 단계 |

## 재사용 후보 프로젝트 (TASK-002 검증 완료)

| 프로젝트 | 확인된 라이선스 | 확인된 릴리스 | 재사용 판정 | 검증 상태 |
|---|---|---|---|---|
| Video Duplicate Finder (0x90d) | **AGPL-3.0** | v4.1.1 (2026-09-25), 활발 | **비교 기준 전용** — 코드 결합/포크 배제, CLI `--action` 삭제 플래그 미호출 | 문서 확인 |
| Czkawka / Krokiet (qarmin) | core/CLI/GTK GUI **MIT**, Krokiet **GPL-3.0-only** | 12.0.2 (2026-09-09), 활발 | 비교 도구 + 캐시/파라미터 설계 참고. 12.0부터 영상 엔진이 similario_core 기반 | 문서 확인 |
| Similario (qarmin) | CLI/Core **MIT**, GUI GPL-3.0 | **릴리스 0건**, 크레이트 0.2.1, push 2026-07-06(5개월 무활동) | **어댑터 PoC 후보 1순위 (조건부)**: 버전 고정 + 합성 데이터 PoC(recall/offset) 통과 시 채택 | 문서 확인 (PoC 대기) |

## 검증 원칙

- 모든 재사용 도구는 **읽기 전용 분석 목적**으로만 사용하고, 외부 도구의 삭제/보존 추천 기능은 호출하지 않는다 (PRD §3).
- 라이선스는 저장소의 LICENSE 파일 원문으로 확인하고, 전이 의존성까지 확인해야 `고정`으로 표기한다.
- 고정 시 버전 태그/커밋·바이너리 SHA-256을 `third_party/` manifest에 기록한다.
