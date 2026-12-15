# 의존성 후보표 (초기판 — TASK-000)

- 기준: PRD v1.0 §4 기술 스택 선정
- **이 표의 모든 버전·라이선스는 PRD 기록 기반이며 TASK-002/003에서 실제 검증 전까지 `미검증`이다.**
- 검증 상태: `미검증` → `문서 확인` → `PoC 확인` → `고정`

| 후보 | 역할 | PRD 기록 라이선스 | 안정 릴리스 | 검증 상태 | 담당 작업 |
|---|---|---|---|---|---|
| .NET 10 | 앱 런타임 (LTS, 2028-11-14 지원 종료) | MIT | 미확인 | 미검증 | TASK-002 |
| Avalonia | GUI 프레임워크 | MIT (기본) | 미확인 | 미검증 | TASK-002 |
| FFmpeg / ffprobe | 영상 입출력 (외부 실행 파일, 버전·해시 고정) | 빌드별 LGPL/GPL | 미확인 | 미검증 | TASK-002/003 |
| PDQ / vPDQ / TMK (Meta ThreatExchange) | 영상 지문 알고리즘 | BSD (저장소) | 미확인 | 미검증 | TASK-002/004 |
| Chromaprint (+fpcalc) | 오디오 지문 | MIT (빌드 선택에 따라 GPL 영향 가능) | 미확인 | 미검증 | TASK-002 |
| audfprint | 오디오 랜드마크 매칭 | 미확인 | 미확인 | 미검증 | TASK-004 |
| SQLite + Microsoft.Data.Sqlite | 메타데이터·증거 저장 | SQLite public domain / MIT | 미확인 | 미검증 | TASK-002 |
| FAISS (CPU binary index) | 대용량 후보 인덱스 (선택) | MIT | 미확인 | 미검증 | TASK-004 |
| VMAF (FFmpeg 통합) | 참조 품질 평가 | BSD+Patent | 미확인 | 미검증 | TASK-004 |
| libmpv | 미디어 재생 (후속 검토) | mpv GPL-2+ / libmpv LGPL 빌드 가능 | 미확인 | 미검증 | 보류 (P2) |
| xUnit (또는 동급) | 테스트 프레임워크 | Apache-2.0 | 미확인 | 미검증 | 구현 단계 |

## 재사용 후보 프로젝트 (TASK-002 검증 대상)

| 프로젝트 | PRD 기록 라이선스 | 재사용 관점 | 검증 상태 |
|---|---|---|---|
| Video Duplicate Finder (0x90d) | AGPL-3.0 | 가장 가까운 비교 기준. 포크는 보류 | 미검증 |
| Czkawka / Krokiet (qarmin) | 크레이트/GUI별 상이 | 캐시·대규모 스캔 비교 기준 | 미검증 |
| Similario (qarmin) | MIT 코어/CLI, GUI GPL-3.0 | MIT 코어 재사용 후보 (어댑터) | 미검증 |

## 검증 원칙

- 모든 재사용 도구는 **읽기 전용 분석 목적**으로만 사용하고, 외부 도구의 삭제/보존 추천 기능은 호출하지 않는다 (PRD §3).
- 라이선스는 저장소의 LICENSE 파일 원문으로 확인하고, 전이 의존성까지 확인해야 `고정`으로 표기한다.
- 고정 시 버전 태그/커밋·바이너리 SHA-256을 `third_party/` manifest에 기록한다.
