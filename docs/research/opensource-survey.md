# 오픈소스 프로젝트 검증 및 활용 가능성 비교 (TASK-002)

- 조사일: 2026-12-15, 조사 방법: GitHub API + 저장소 원문(README/LICENSE/소스) 직접 확인 (librarian 서브에이전트, 레이트리밋 없음)
- 근거: PRD §2 기존 솔루션 조사, §3 재사용 Gate, §19.1 라이선스 사전 검토
- 판단 필터: **INV-01(unknown 구간 누수 방지)·INV-03(직접 검증 관계)·INV-04(외부 도구 삭제 기능 미호출)**

## 1. 검증 결과 요약 (사실)

| 프로젝트 | 최신 릴리스/상태 | 라이선스 | 재사용 가치 | 주요 제약 |
|---|---|---|---|---|
| **Video Duplicate Finder** (0x90d) | v4.1.1 (2026-09-25), 활발 (push 2026-11-15), 스타 4,012 | **AGPL-3.0** (AI 컴포넌트: ONNX Runtime MIT·DINOv2 Apache-2.0·오디오 파이프라인 LGPL 2.1) | GUI+CLI+Web 통합, 오디오 부분 클립 탐지(offset 컬럼), pHash 옵션, DINOv2 임베딩(선택) — 완성도 높은 올인원 | AGPL 전염성 → 코드 결합/포크 사실상 곤란, 외부 프로세스 연동만 가능 |
| **Czkawka/Krokiet** (qarmin) | 12.0.2 (2026-09-09), 매우 활발 (push 2026-12-14), 스타 36,174 | czkawka_core·CLI·GTK GUI **MIT**, Krokiet·Cedinia **GPL-3.0-only**(Slint 요건) | **czkawka_core(MIT) 라이브러리 재사용 가능**. 12.0부터 비디오 탐지 엔진이 similario_core 기반. 시그니처+오디오 캐시 내장 | 구 "time window/clip" 모드 명칭은 12.x에서 윈도우/SameContent/SubClip 파라미터로 대체(구 명세 문서 부재). 코어는 Rust |
| **Similario** (qarmin) | **릴리스·태그 0건** (크레이트 0.2.1, 생성 2026-05-22, push 2026-07-06 — 약 5개월 무활동, 스타 8) | CLI·Core **MIT**, GUI 전체 **GPL-3.0**, 루트 LICENSE 없음(크레이트별 분산) | 3D-DCT 1000비트 시공간 해시, SubClip **offset_ms JSON 출력**, anti-daisy-chain 대표본 검증. **czkawka 12.x 실제 채택** | 초기 단계·문서 빈약(CLI 사용법 소스에서만 확인), CLI는 오디오 지문 미사용(audio_fingerprint: false 하드코딩) |
| **ThreatExchange PDQ/vPDQ/TMK** (Meta) | **전용 릴리스·태그 없음 — rolling main** (저장소 릴리스는 HMA hma-v1.2.2, 2026-11-04) | **BSD-3-Clause** (번들 CImg.h 예외 명시) | PDQ 256비트 프레임 해시(해밍 ≤31 권장, 품질 ≤49 폐기), vPDQ 프레임+timestamp(초) 지문, TMK 고정길이 전체 지문 | **vPDQ Python 바인딩 Windows 미지원**, C++/CMake/FFmpeg(libav*) 직접 빌드 필요, TMK는 클립 매칭 부적합(공식 비교표 명시) |
| **Chromaprint/fpcalc** (acoustid) | v1.6.2 (2026-10-15) | 소스 MIT + 번들 FFmpeg LGPL 2.1 = **전체 LGPL 2.1**; FFTW3 빌드 시 바이너리 **GPL** (KissFFT/FFmpeg는 非GPL) | fpcalc `-raw`(비압축), `-chunk/-overlap/-ts`, `-json`, **완전 오프라인**(네트워크 코드 없음) | **`-length` 기본 120초 제한**(g_max_duration=120) — 긴 방송은 명시적 옵션 필요 |

출처(주요): 각 저장소 README/LICENSE/소스 원문 및 api.github.com. 상세 인용은 조사 원문 보존 세부 참조(아래 §4).

## 2. 활용 가능성 비교 — 사용자 지시 3번 (PRD §3 재사용 Gate 관점)

### 2.1 Video Duplicate Finder — **비교 기준으로만**

- 장점: 가장 가까운 완성 기준. 오디오 부분 클립 탐지에 Clip Offset 제공(§PRD 예상과 일치), CLI JSON 출력 존재.
- 판정: **AGPL-3.0이므로 VAG(MIT 후보)에 코드 결합 불가**. VDF를 "분석 전용 외부 비교 도구"로만 사용 — 사본 50~200개 입력해 결과를 VAG 정답셋 비교 기준으로 활용 (PRD §2 권고와 동일).
- INV-04 준수 조건: CLI `--action`(삭제 전략 플래그)은 **절대 사용하지 않고** 스캔/비교만 수행.
- INV-01/03: VDF는 unknown 구간 partition이나 직접 검증 증거 모델이 없음 → VAG 자체 커버리지 검증기 필요성 재확인.

### 2.2 Czkawka/Krokiet — **MIT 코어 참고·캐시 설계 참고**

- czkawka_core가 MIT이고 12.x의 영상 엔진(similario_core)이 윈도우 기반 SameContent/SubClip 판정 + offset 개념을 제공 → INV-01과 부합하는 방향성.
- 단, (a) 코어가 Rust — C#/.NET 1차 스택에서는 외부 프로세스/FFI 연계 필요, (b) 12.x 파라미터 체계(duration_tolerance 20%, min_matching_windows 0.6 등)는 VAG와 도메인이 다름, (c) GUI(Krokiet)는 GPL — 참조만.
- 판정: **라이브러리 직접 결합은 보류, 비교 도구 및 캐시/파라미터 설계 참고**. PRD §2 "정밀도·캐시·대규모 스캔 비교 기준" 유지.

### 2.3 Similario — **어댑터 PoC 1순위 (조건부)**

- PRD §3 예상("MIT 코어/CLI 우선 재사용 후보")이 **사실로 확인**: CLI JSON에 SubClip `offset_ms`·visual_score 포함 → 시간 위치 증거 출력 가능 = 재사용 Gate의 "지문·오프셋·개별 증거 출력" 요건을 부분 충족.
- 단 R-11 위험 **실증**: 무릴리스·5개월 무활동·스타 8·문서 빈약. czkawka 12.x 채택이 유일한 외부 신뢰 사례.
- 판정: **버전 고정(크레이트 0.2.1 또는 특정 커밋) + 합성 데이터 PoC로 recall/offset 정확도 검증 통과 시에만 어댑터 채택**. CLI의 오디오 비교 미사용 → 오디오 증거는 VAG 자체(Chromaprint)로 구축.
- INV-03 관련: anti-daisy-chain 대표본 검증은 "그룹 정화" 목적이며 VAG의 "직접 검증된 에지" 모델과 다름 → 그룹 결과를 보존 근거로 쓰지 않음.

### 2.4 PDQ/vPDQ/TMK — **PDQ 알고리즘 채택 검토 유지, vPDQ Windows 경로 재검토**

- PDQ: 256비트+품질 점수, C++ 참조 구현 — PRD §4.1 "PDQ C++ BSD 구현을 얇은 워커 어댑터로 사용 검토" 유지 타당. 해밍 ≤31은 "실험 시작점"으로 기록(공식 권장값이지 안전 threshold 아님 — PRD §10.1과 일치).
- **vPDQ: Python 바인딩 Windows 미지원** → Windows 1차 대상에서 Python 경로 배제. 대안: (a) C++ 참조 구현을 직접 빌드해 CLI/라이브러리화, (b) PDQ 프레임 해시를 직접 추출해 VAG 자체 시간 정렬(L5)로 vPDQ의 "구간 매칭" 기능을 대체. (b)가 PRD 아키텍처(M10 TemporalMatcher)와 일치하며 의존성을 줄임.
- TMK: 클립 매칭 부적합 공식 확인 → PRD §7.1 판정("부분 클립 요구에 부적합")과 일치. 동일 길이 후보 보조로만.
- rolling main 운용 → 채택 시 커밋 SHA 고정 필수 (dependency-candidates 갱신).

### 2.5 Chromaprint — **오디오 지문 1차 원천 확정 후보**

- fpcalc 완전 오프라인 확인, `-raw` 지문으로 시간축 연속 비교 가능. PRD §7.2가 예상한 "fpcalc 기본 분석 길이 제한"이 **실제로 존재(기본 120초)** → 통합 시 반드시 `-length` 명시 (검증 항목 → TASK-004/T002 PoC).
- 라이선스: LGPL 2.1 (FFmpeg FFT 기반 빌드). FFTW3로 빌드하면 GPL → **FFmpeg 기반 빌드만 사용**.

## 3. 종합 판정 (PRD §3 전략표 갱신)

| 전략 | Phase 0 판정 |
|---|---|
| 기존 앱 그대로 사용 | 도입은 빠르나 안전·품질·구간 정책 통제 불가 → **유지: 사전 조사·후보 탐지용** |
| VDF 포크 | AGPL 확정 → **배제 확정** (코드 결합 금지, 외부 비교 도구로만) |
| Similario 코어 활용 | MIT·offset 출력 확인, 단 성숙도 위험 → **어댑터 PoC 후보 1순위 (버전 고정·검증 통과 조건부)** |
| 혼합 신규 개발 | VDF 대안 없음(PDQ Windows 경로, unknown 모델, 트랙 보존 모두 자체 구현 필요) → **권장 유지 (PRD §3 권장과 동일)** |
| 완전 신규 알고리즘 | 디코더·신호처리 재발명 → **배제 유지** (FFmpeg+PDQ+Chromaprint 조합 유지) |

**INV 필터 결과**: 세 후보 도구 모두 INV-01(unknown partition)·INV-03(직접 검증 에지)을 제공하지 않음 → 이 부분은 VAG 자체 설계(M10/M11/M13)로 확정. 재사용은 "후보 생성 + 오프셋 증거" 역할에 한정.

## 4. 조사 원문 보존 (세부 인용)

### Video Duplicate Finder
- 릴리스: v4.1.1 (2026-09-25, prerelease 아님), 데일리 태그 4.1.x(2026-07-07, 커밋마다 재빌드), AI 모델 태그 ai-models-v1(2026-07-12) — https://github.com/0x90d/videoduplicatefinder/releases/tag/v4.1.1
- 라이선스: AGPL-3.0 (LICENSE, README "licensed under AGPLv3") — https://github.com/0x90d/videoduplicatefinder/blob/master/LICENSE
- 기능: FFmpeg 썸네일 해시 + optional pHash(`--use-phash`), 부분 클립 탐지(오디오 지문, Chromaprint류 크로마+슬라이딩 윈도우 해밍, Clip Offset 컬럼, `--partial-clip-detection`), AI 임베딩(DINOv2 via ONNX Runtime, 기본 off, `--ai-matching`), CLI(vdf-cli, `--format json|text|csv`) — https://github.com/0x90d/videoduplicatefinder/blob/master/README.md
- 활동: 최종 push 2026-11-15, 스타 4,012 — https://api.github.com/repos/0x90d/videoduplicatefinder

### Czkawka/Krokiet
- 릴리스: 12.0.2 (2026-09-09) — https://github.com/qarmin/czkawka/releases/tag/12.0.2
- 라이선스: 저장소 전체 MIT, 이미지/오디오 CC BY 4.0, GTK GUI+CLI MIT, Krokiet·Cedinia GPL-3.0-only(Slint 요건), czkawka_core `license = "MIT"` — https://github.com/qarmin/czkawka/blob/master/README.md , https://github.com/qarmin/czkawka/blob/master/czkawka_core/Cargo.toml
- 엔진 교체: 12.0.0 체인지로그 "Switched visual video duplicate detection engine from vid_dup_finder_lib to similario_core" (`similario_core = "0.2.1"`) — https://github.com/qarmin/czkawka/blob/master/CHANGELOG.md
- 파라미터(코드): 윈도우 기본 5, duration_tolerance 20%, min_matching_windows 0.6(SameContent), subclip_min_match 0.5, 레터박스 crop_detect 기본 on, rusty-chromaprint 오디오(유사도 80% 등) — https://github.com/qarmin/czkawka/blob/master/czkawka_core/src/tools/similar_videos/mod.rs
- 캐시: VideosEntry.signature(serde) + VideoAudioEntry(오디오 지문 캐시) — 동일 파일
- CLI: czkawka_cli 존재(GUI 중심, CLI 다양성 제한 명시) — https://github.com/qarmin/czkawka/blob/master/czkawka_cli/README.md
- 활동: push 2026-12-14, 스타 36,174

### Similario
- 상태: 저장소 생성 2026-05-22, 릴리스/태그 0건, 크레이트 3종 모두 0.2.1, push 2026-07-06, 스타 8 — https://api.github.com/repos/qarmin/similario
- 라이선스: CLI/Core MIT(similario_cli/LICENSE, similario_core/LICENSE), GUI 코드 부분 MIT + GUI 전체 GPL-3.0(Slint 요건), 루트 LICENSE 없음 — https://github.com/qarmin/similario/blob/master/README.md
- 알고리즘: 16×16 회색조 프레임 N윈도우(기본 5윈도우×16프레임) → 3D DCT → 1000비트 이진 해시; 레터박스 감지·크롭 옵션; 길이 버킷팅(±20%) O(n²) 완화; SimilarityKind::SubClip { offset_ms, clip_is }; anti-daisy-chain 대표본 검증(cluster_into_groups); 그룹 분류 Identical/SameContent/SubClip/Similar — https://github.com/qarmin/similario/blob/master/similario_core/src/compare/mod.rs
- CLI: `similario scan <dirs> [--tolerance] [--output text|json] [--windows] [--skip] ...`, JSON에 SubClip offset_ms·visual_score 포함 — https://github.com/qarmin/similario/blob/master/similario_cli/src/main.rs
- 제약: CLI 스캔 audio_fingerprint: false 하드코딩 — 동일 파일
- 기타: README "This project was developed with the assistance of AI", Changelog.md 존재

### ThreatExchange PDQ/vPDQ/TMK
- 라이선스: BSD-3-Clause "BSD License for ThreatExchange software, Copyright (c) Meta Platforms, Inc. and affiliates", pdq/cpp의 CImg.h는 별도 라이선스 명시 — https://github.com/meta/ThreatExchange/blob/main/LICENSE
- PDQ: 256비트 해시+품질 점수, Hamming distance 비교, 권장 임계값 해밍 ≤31/품질 ≤49 폐기, C++ 참조(+PHP/Python/Java/WASM) — https://github.com/meta/ThreatExchange/blob/main/website/content/hashing/pdq/algorithm.md
- vPDQ: 프레임 단위 PDQ+frame number/quality/timestamp(초), 구간 매칭 지원, C++ 참조(C++14/CMake/FFmpeg libav*) + Cython Python 바인딩(**Windows 미지원**), 매칭은 "bag of hashes" 퍼센트 출력 — https://github.com/meta/ThreatExchange/blob/main/vpdq/README.md , https://github.com/meta/ThreatExchange/blob/main/vpdq/python/README.md
- TMK: 고정 길이 지문(.tmk), level-1/2 점수(권장 0.7), 클립 매칭 약함(비교표 ❌) — https://github.com/meta/ThreatExchange/blob/main/tmk/README.md
- 릴리스: PDQ/vPDQ/TMK 전용 태그 없음(rolling main, push 2026-12-14), PyPI로 vpdq 배포 — https://github.com/meta/ThreatExchange/releases

### Chromaprint/fpcalc
- 릴리스: v1.6.2 (2026-10-15) — https://github.com/acoustid/chromaprint/releases/tag/v1.6.2
- 라이선스: "own source code ... MIT ... include some parts of the FFmpeg library, which is LGPL 2.1. As a whole ... LGPL 2.1"; FFTW3 빌드 시 바이너리 GPL, KissFFT는 퍼미시브 폴백 — https://github.com/acoustid/chromaprint/blob/master/LICENSE.md
- fpcalc: `-raw`(콤마 구분 uint32), `-signed`, `-length SECS`(**default 120**, g_max_duration=120), `-chunk/-overlap/-ts/-algorithm 1-5/-json/-plain` — https://github.com/acoustid/chromaprint/blob/master/src/cmd/fpcalc.cpp
- 오프라인: fpcalc 소스에 네트워크 코드 없음(AcoustID 서버 조회는 별도 단계) — 동일 파일

### 미확인 항목 (확인 실패 없음)
1. vPDQ 매칭 출력의 "초 단위 구간" 전용 구조화 필드 (README는 퍼센트 출력 + 프레임 timestamp만 확인; timestamp(sec)로 구간 환산은 가능)
2. czkawka 구버전(≤11.x) "time window/clip" 모드의 정확한 명세 (현행 문서 부재)
3. Similario GUI 실행 상태 (릴리스 바이너리 없음)
