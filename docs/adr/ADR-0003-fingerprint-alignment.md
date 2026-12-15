# ADR-0003: 영상·오디오 지문 및 시간 정렬

- 상태: **제안** (Phase 0 보고 후 사용자 승인 시 수락)
- 날짜: 2026-12-15 | 근거: `docs/research/fingerprint-indexing.md` (TASK-004), `docs/research/ffmpeg-decode-paths.md` (TASK-003), PRD §7~§8, §11

## 맥락

영상/오디오 지문 알고리즘과 부분 중복(구간) 판정 방식을 결정해야 한다. INV-01(unknown 누수 방지), INV-02(트랙 보존)가 제약이다.

## 결정

1. **영상 지문**: PDQ 256비트(BSD-3, C++ 참조 구현)를 얇은 워커 어댑터로 1차 채택. pHash(64비트)는 베이스라인/보조. 3D-DCT(Similario)는 정적 방송 오탐 완화 실험 대안. TMK는 동일 길이 보조로 후순위(클립 매칭 부적합 공식 확인).
2. **오디오 지문**: Chromaprint raw 시퀀스(fpcalc `-raw -ts`) 1차. **`-length` 기본 120초 제한 → 항상 명시 지정**. FFTW3 아닌 FFmpeg 기반 빌드 사용(LGPL 2.1 유지).
3. **시간 정렬·구간 판정: VAG 자체 구현** — vPDQ는 Windows Python 바인딩 미지원(R-13)으로 의존성 제거. offset 히스토그램 투표 → RANSAC(tB=a·tA+b) → piecewise 구간 → 후보 창 한정 local alignment.
4. **디코딩 경로**: CPU 소프트웨어 디코딩 기본. D3D11VA는 HEVC 연속 분석 한정 보조(실측 1.39~1.50× 이득), 희소-seek 모드 배제(CPU 2.33× 우위). 런타임 capability probe + 로그 기반 폴백 감지.
5. **지문 입력 정규화 명시 고정**: D3D11VA 다운로드 출력은 `nv12(csp:unknown)` — 지문 전 `format=yuv420p` + 색공간/레인지 명시 필수 (TASK-003 PSNR 실측 근거: raw 비교 PSNR=inf로 디코딩은 동일, 정규화가 유일한 변주원).

## 근거

- PDQ 공식: 256비트+품질 점수, 해밍 ≤31 권장(실험 시작점이지 안전 threshold 아님).
- Chromaprint fpcalc 원문: `-raw`, `-length` 기본 120, 오프라인 확인.
- 실측: 48회 디코딩 비교, 폴백 0건, 지문 일관성 원인 분리.

## 대안 (기각·보류 이유)

- vPDQ 직접 의존: Windows 미지원 + C++ 빌드 부담 — 기각(필요 시 C++ 참조 구현 빌드 재검토).
- D3D11VA 전면 채택: H.264/AV1에서 CPU보다 느림, seek 열위 — 기각.
- 로컬 임베딩(DINOv2): P2 전용, 자동 처리 근거 불가 — 보류.

## 실패 시 fallback

- PDQ C++ 어댑터 빌드 실패 시: pHash/dHash(C# 구현)만으로 시작 → PDQ 재시도.
- Chromaprint 방송 도메인 부적합 확인 시: 랜드마크 방식(MIT audfprint 알고리즘 참조)으로 확장.
- GPU 경로에서 지문 불일치 발생 시: 해당 코덱 GPU 즉시 비활성화(CPU 고정).
