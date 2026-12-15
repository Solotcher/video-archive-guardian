# ADR-0005: FFmpeg 빌드·배포 라이선스 전략

- 상태: **제안** (Phase 0 보고 후 사용자 승인 시 수락)
- 날짜: 2026-12-15 | 근거: `docs/research/local-environment.md`, `docs/research/opensource-survey.md`, PRD §4.1, §19.1

## 맥락

VAG는 FFmpeg/ffprobe를 외부 실행 파일(절대경로, 버전·해시 고정)로 사용한다. 로컬에 설치된 ffmpeg 9.0.1 gyan.dev "full" 빌드는 **GPL v3** 구성(`--enable-gpl --enable-version3`)으로 확인됨. VAG 앱은 MIT 후보이며 무료 배포를 목표로 한다.

## 결정

1. **개발·PoC 단계**: 로컬 설치된 gyan.dev full 빌드(9.0.1)를 그대로 사용 — GPL 빌드를 **내부 사용**하는 것은 의무 없음. 다만 VAG가 이 바이너리를 **번들 배포하면 GPL v3 의무**(소스 제공 등)가 발생함을 명확히 기록.
2. **배포 전략 (구현 단계 착수 전 최종 확정)**: 기본안 = **LGPL 구성 FFmpeg 빌드를 번들**(VAG MIT 유지) + 필요 코덱(dav1d 등 LGPL 호환 디코더) 검증. GPL 의무 수용안 = GPL 빌드 번들 + VAG 라이선스 재검토(GPL 호환 또는 프로세스 분리 논쟁 회피 위해 둘 다 외부 실행 파일 유지).
3. **Chromaprint**: FFmpeg 기반 빌드(LGPL 2.1)만 사용 — FFTW3 빌드(GPL) 배제.
4. **버전 고정**: 사용 도구 전부 `third_party/`에 버전·빌드 출처·SHA-256 manifest 기록 (TASK-005 완료 후 작성). 임의 최신 버전 추종 금지.
5. VDF는 번들하지 않는다(AGPL) — 비교 도구는 사용자가 별도 설치한 바이너리를 지정하는 방식만.

## 근거

- gyan.dev full 빌드 구성 원문(ffmpeg -version 출력) 확인 — d3d11va/amf/chromaprint/libvmaf 활성.
- Chromaprint LICENSE.md 원문: 전체 LGPL 2.1, FFTW3 빌드 시 GPL.
- PRD §19.1: 배포 가능 빌드만 번들, license/소스·빌드 옵션·고지 제공.

## 대안 (기각·보류 이유)

- GPL 빌드 즉시 번들 + VAG를 GPL로: MIT 목표와 충돌 — 보류(옵션 2로만 검토).
- 자체 컴파일: 빌드 관리 비용 — 필요 시에만.
- 코드 결합(libav* P/Invoke): 라이선스·안전 복잡도 증가 — 외부 프로세스 원칙 유지.

## 실패 시 fallback

- LGPL 빌드에서 필요 코덱 누락 시: GPL 의무 수용안(옵션 2) 전환 또는 코덱별 별도 번들 검토 — 사용자 승인 필요.
- 도구 바이너리 재현 불가 시: SHA-256 manifest 기준 오류로 작업 중단(fail closed).
