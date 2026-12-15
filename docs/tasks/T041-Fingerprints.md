# TASK T041: visual/audio fingerprint providers

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T040 (완료), fpcalc v1.6.2 확보 (완료). PRD §20.2 T041 — 검증: **PTS/normalization/cached chunks**
- 근거: PRD §7.1~7.2, M07·M08, ADR-0003, TASK-002 원문 검증(fpcalc -raw·-length 기본 120초)

## 목표

영상 프레임 지문(pHash-DCT 64비트)과 오디오 지문(Chromaprint raw) 제공자를 구현하고, fingerprints 테이블 캐시로 증분을 지원한다.

## 범위 결정 (ADR-0003 순서 유지 — 명시)

- 오디오: **fpcalc `-raw -length` 명시 지정**(기본 120초 제한 회피, PRD §7.2) — 원시 지문 uint[] + duration 파싱
- 영상: **pHash-DCT 16×16→64비트**를 1차 제공자로 우선 구현(PRD §4.1 "pHash는 베이스라인" — 실험·캐시 구조 확립 목적). **PDQ C++ 어댑터는 별도 TASK로 진행**(ThreatExchange pdq/cpp CMake 빌드 필요) — 1차 지문 교체는 후속 TASK에서 수행하며 ADR-0003의 PDQ 1차 방침은 유지된다.
- MediaWorker.ExtractGrayFrames 사용(fps 기반 프레임, frame index×1/fps = 시간 기준 — PTS 정밀 정렬은 후속 확장)

## 허용 수정 범위

- `src/Archive.Application/`(AudioFingerprinter·VisualFingerprinter·MediaWorker.Run internal화), `tests/Unit/`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 실제 사용자 미디어 접근 (테스트는 lavfi 합성만)
- 임계값을 안전 threshold로 취급 금지 (PRD §10.1 — 실험 시작점)
- 지문 캐시를 (size,mtime) 검증 없이 재사용 금지 — version_id(스캔 시각 버전) 기반 캐시

## 핵심 동작 명세

1. `AudioFingerprinter.Compute(path, lengthSeconds=0, ct)`: fpcalc `-raw -length 0` → `FINGERPRINT1=` 콤마 구분 uint[] + `DURATION=` 파싱
2. `VisualFingerprinter.Compute(path, fps, ct)`: ExtractGrayFrames → 프레임별 16×16 DCT → 좌상단 8×8 저주파 → AC 중앙값 기반 64비트 해시, frame index와 함께 반환
3. 캐시: fingerprints 테이블 — 오디오(modality='chromaprint-raw', params_hash=length), 영상(modality='phash', algorithm='phash-dct16-v1', chunk_no=frame index, blob_ref=16hex)
4. `VisualFingerprinter.Hamming(ulong, ulong)`: PopCount(a^b)

## 검증 조건 (완료 판정)

`dotnet test` 통과:
1. 오디오: sine 5초 → raw 지문 비어있지 않음, 재계산 동일, duration 파싱
2. 오디오 캐시: 2회 Compute — 두 번째는 캐시 사용(재실행)
3. 영상: testsrc2 5초 @1fps → 5프레임 해시, 각 해시 64비트
4. 영상 유사성: 같은 콘텐츠 재해시 동일; 다른 콘텐츠 간 hamming이 유사 쌍보다 평균적으로 큼(실험 시작점)
5. Hamming 단위 검증: (0,0)→0, (0,~0)→64
6. 캐시: fingerprints 행 수 변화로 증분 확인
7. Temp 합성만 사용
