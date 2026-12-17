# Video Archive Guardian (VAG)

콘텐츠 기반 중복 영상 판별 및 최적 원본 보존 프로그램 — Windows 11 데스크톱/CLI.

**원칙: 데이터 손실 방지 > 저장 공간 확보 > 처리 속도.** "영상이 중복"이라는 판정만으로 파일 이동·삭제를 허용하지 않으며, 기본값은 읽기 전용 분석과 드라이런입니다.

## 상태

**Phase 0 (기술 조사·타당성 검증) 완료** — 상세 설계는 [PRD v1.0](docs/PRD.md), 결정 근거는 [docs/adr/](docs/adr/), 조사 결과는 [docs/research/](docs/research/).

- 기술 선정: C# / .NET 10 LTS / Avalonia (MIT), FFmpeg·PDQ·Chromaprint 조합 — [ADR-0001~0005](docs/adr/)
- 디코딩 실측: CPU 기본 + D3D11VA(RX 7600)는 HEVC 연속 분석 한정 보조 — [결과](docs/research/ffmpeg-decode-paths.md)
- Domain 골격 구현 착수 (`src/Archive.Domain`, 단위 테스트 15개 통과)
- **Phase 1 읽기 전용 MVP 구현 완료 — GATE B 독립 검수 대기** (진행: [STATUS.md](docs/STATUS.md), 검수 요청: [GATE-B-SUBMISSION.md](docs/gate/GATE-B-SUBMISSION.md), 4차 지시서: [next4.md](docs/next4.md))

## 문서 지도

| 경로 | 내용 |
|---|---|
| [docs/PRD.md](docs/PRD.md) | 마스터 요구사항 (PRD v1.0) |
| [docs/adr/](docs/adr/) | 기술 선택 ADR (재사용·언어/GUI·지문·인덱스·배포 라이선스) |
| [docs/research/](docs/research/) | Phase 0 조사·실측·위험 register·최종 대조 |
| [docs/checkpoints/](docs/checkpoints/) | 세션 재개용 체크포인트 |
| [benchmarks/](benchmarks/) | 디코딩 벤치마크 스크립트·결과 |
| [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) | 오픈소스 라이선스·재배포 조건 |

## 개발 방식

PRD §20.3 에이전트 실행 규칙 기반:

- 모듈별 작은 커밋 + 체크포인트(`docs/checkpoints/`) 관리
- 세션 재개 시 PRD → STATUS → 최신 체크포인트 순서로 복구
- 실제 사용자 원본 영상은 어떤 단계에서도 수정·이동·삭제하지 않으며, 검증은 합성 데이터·별도 사본으로만 수행
- 자동 처리는 바이트 동일(EXACT_ELIGIBLE)에 한정, 영구 삭제는 최종 버전에서도 별도 승인 필요

## 라이선스

본 프로젝트 코드는 MIT (릴리스 시 확정). 번들 외부 도구의 라이선스 의무는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 참조.
