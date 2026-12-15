# THIRD_PARTY_NOTICES

Video Archive Guardian(VAG)이 사용·참조하는 오픈소스의 라이선스와 재배포 조건 정리.

- 조사 기준일: 2026-12-15. 라이선스 원문은 각 저장소에서 확인했으며, 배포 시점에 재확인 필요.
- 상세 검증 기록: `docs/research/opensource-survey.md`, `third_party/DEPENDENCIES.md`, ADR-0005.

## 1. 직접 번들(배포) 대상 — 구현 단계에서 최종 확정

| 구성요소 | 버전(기준) | 라이선스 | 재배포 조건과 VAG 처리 |
|---|---|---|---|
| FFmpeg / ffprobe | 9.0.1 (gyan.dev full) | **GPL v3** (이 빌드 구성) | 개발·PoC 내부 사용은 의무 없음. **번들 배포 시 기본안은 LGPL 구성 빌드로 교체**(ADR-0005) — 그 경우 LGPL 조항(소스 제공 링크·고지) 이행. GPL 빌드 수용 시 VAG 라이선스 정책 재검토 |
| Chromaprint (fpcalc) | v1.6.2 | **LGPL 2.1** (FFmpeg 기반 FFT 빌드) | LGPL 고지·소스 안내 이행. **FFTW3 기반 빌드는 GPL이라 배제** |
| SQLite | 공개 도메인 | Public Domain | 조치 불요 (고지 권장) |

## 2. 런타임·프레임워크

| 구성요소 | 라이선스 | 재배포 조건 |
|---|---|---|
| .NET 10 (런타임/SDK) | MIT | self-contained 배포 시 .NET 고지문 포함 |
| Avalonia | MIT (기본) | 고지문 포함. 상용 컴포넌트 제외 확인 |
| Microsoft.Data.Sqlite / xUnit | MIT / Apache-2.0 | 고지문 포함 |

## 3. 분석 전용 외부 도구 — **번들 금지, 사용자 별도 설치**

| 도구 | 라이선스 | VAG 처리 |
|---|---|---|
| Video Duplicate Finder v4.1.1 | **AGPL-3.0** | 코드 결합·포크·번들 배제 (ADR-0001). 사용자가 별도 설치한 바이너리를 지정하는 방식만. CLI 삭제 플래그(`--action`) 미호출 |
| Czkawka CLI 12.0.2 | MIT (core) | 비교 기준 보조. 번들 금지 |

## 4. 알고리즘 참조 소스

| 소스 | 라이선스 | 조건 |
|---|---|---|
| Meta ThreatExchange — PDQ | BSD-3-Clause | 저작권 고지 유지, 보증 부인 고지 포함. 번들 CImg.h는 별도 라이선스(사용 파일 확인) |
| Similario (similario_core/cli) | MIT (Core/CLI) | 고지문 포함. **GUI 부분은 GPL-3.0 — 결합 금지** |
| audfprint | MIT | 알고리즘 문헌 참조 목적 |

## 5. 조치 의무 요약 (릴리스 Gate)

1. 모든 고지문(NOTICE)·라이선스 원문을 설치 패키지에 동봉
2. LGPL/GPL 구성요소의 소스 제공 안내(링크 또는 동봉) 이행
3. 빌드 옵션·버전·SHA-256 manifest 공개 (`third_party/DEPENDENCIES.md`)
4. SBOM(SPDX/CycloneDX) 생성 — 릴리스 전
5. 본 문서는 배포 버전마다 실제 번들 목록과 일치하도록 갱신

> 본 문서는 엔지니어링 검토 결과이며 법률 자문을 대체하지 않는다.
