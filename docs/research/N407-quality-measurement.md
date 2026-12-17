# N4-07 실해상도 품질 측정 실측 보고 (2026-12-17)

> next4.md §3 N4-07. 시작 HEAD `9cbf06a`. 합성 코퍼스(lavfi, seed 고정)만 사용 — 실제 방송 원본 미접근.
> 스크립트: `benchmarks/create_quality_corpus.ps1` / CSV: `benchmarks/results/quality-corpus-N407.csv`
> 코퍼스 scratch: 로컬 생성, Git 제외(`benchmarks/data` 무시).

## 1. 코퍼스 구성 (재현 가능 — seed 고정)

원본: 1080p(1920×1080) 30fps 60초 testsrc2 + pink noise(seed=42), H.264 CRF 18.
변형 12종: 재인코딩(CRF23/35), 540p→1080p lanczos 업스케일, 프레임 드롭(30→10→30fps),
VFR(setpts), 블러(gblur σ=2), 오디오 +9dB 클리핑, HEVC/AV1 코덱 변경, 진짜 1440p 원본,
텍스트 장면(drawtext), 60fps 원본.

## 2. 실측 결과 (libvmaf 기본 모델 vmaf_v0.6.1, ffmpeg 9.0.1 gyan full build, min-res scale + fps=30 정규화)

| 변형 | VMAF | 판정 | 비고 |
|---|---|---|---|
| recode-crf23 | 97.23 | 정상 | 내부 PSNR 44.5dB, adm2 0.99 — 모델 정상 동작 확인용 |
| recode-crf35 | 89.70 | 정상 | 블록 168(원본 95 대비 증가) — 저비트레이트 재인코딩 감지 |
| **up-540p** | **99.73~100** | **결함 포화** | 내부 PSNR 36.4dB(명백 손실)인데 VMAF 100 — 신뢰 불가 |
| framedrop | 53.50 | 정상 | 프레임 드롭 강한 감지 |
| vfr | 28.27 | 시간축 어긋남 | fps=30 재샘플링에서 프레임 매칭 붕괴 — VFR 콘텐츠 측정 한계 실측 |
| **blur** | **100.000000 고정** | **결함 포화** | 내부 PSNR 34.4dB인데 100 — 신뢰 불가 |
| audio-clip | 99.90(비주얼 copy) | 정상 | **오디오 peak 0.0dB** — 클리핑 감지(원본 -0.8dB) |
| hevc | 98.47 | 정상 | 코덱 무관성 확인 |
| av1 | 98.55 | 정상 | 코덱 무관성 확인 |
| ref-1440p | 40.86 | 정상 측정·해석 주의 | **진짜 고해상도가 1080p로 다운스케일 비교되어 낮게 나옴** — testsrc2 고주파 특성. "VMAF 절대 임계로 원본 단정 금지"의 실측 사례 |
| text-scene | 51.03 | 정상 | 텍스트 박스 오버레이 차이 반영 |
| ref-60fps | 72.80 | 정상 | 60→30fps 샘플링 차이 |

측정 비용: 쌍당 305~544초(1080p 60초 전체) — 10s 상한 샘플 대비 전체 길이 측정 비용 실측.

## 3. libvmaf 스코어링 결함 (신규 발견 — N4-07 핵심 실측)

> **갱신(빌드 비교 실험 — 사용자 지시 §3)**: 대체 빌드(BtbN ffmpeg N-130073·gcc 16.2.0)에서
> 동일 대조군 재측정 — **모든 케이스 소수점까지 동일**(identical 97.160481·blur 100.000000·
> upscale 99.999106·different 0.000000). `benchmarks/results/libvmaf-build-comparison-N408.csv`.
> **빌드 고유 결함이 아니라 libvmaf v0.6.1 모델의 고유 산출** — ffmpeg 빌드 교체로 해결되지 않는다.
> 변인 분리: 입력 순서 교체 시 blur 100→50.8(비대칭 — 참조가 blur면 모션/ADM 기준이 달라짐),
> 모델 명시(vmaf_v0.6.1)·프레임 동기화 최소(setpts/fps 제거)는 결과 무영향.
> **판정 조정**: "빌드 결함" → "libvmaf v0.6.1 모델이 testsrc2 유형+블러·업스케일 왜곡에서
> 손상을 식별하지 못하는 모델 한계(PSNR 32dB 차이를 인지하지 못함)". VmafIsDefect 방어는
> "VMAF가 품질 차이를 반영하지 못하는 구간을 제외"하는 목적으로 유지 타당 — 단, 근본 원인은
> 모델 한계이므로 상류(libvmaf) 대응 여부는 별도. VMAF 단독 보존 판정 금지는 기존 구조로 유지
> (QualityMeasurer는 근거 표시만·TrackQualityComparer는 vmaf 미포함 → Unknown 차원 → Hold).

**재현**: 참조(원본 1080p) vs gblur·lanczos-업스케일 변형에서 VMAF 99.73~100.000000 포화.
**교차 검증**:
- ffmpeg `psnr` 필터(같은 프레임): 25.5~32dB — 명백한 픽셀 차이 존재
- libvmaf 내부 feature `psnr_y`: 34.4dB(blur)·36.4dB(up-540p) — libvmaf도 픽셀 차이를 **인지**
- libvmaf 내부 `integer_adm2`: **1.13** (정상 재인코딩 crf23 쌍은 0.988) — ADM feature 이상치 동반
- 정상 대조: crf23 쌍 psnr_y 44.5dB → VMAF 94.5~98.9 (스코어링 정상)
- libvmaf 자체 정상성: smptebars vs testsrc2 → 0.0, 동일 소스 자기비교 → 99.79 (필터 동작 정상)
- 입력 뒤집기(blur=참조) → 50.8: 비대칭 극단으로 참조 방향 의존성도 비정상

**결론**: libvmaf v0.6.1 모델의 스코어링 한계 — 블러·업스케일 유형 왜곡 쌍에서 점수 포화
(빌드 무관 — gyan·BtbN 동일). **저차이(고품질) 쌍의 VMAF 절대값 신뢰 불가.**

**방어(구현 완료, fail closed)**: `QualityMeasurer.VmafIsDefect(vmaf >= 99.95)` —
VMAF가 품질 차이를 반영하지 못하는 구간은 측정 실패로 처리(행 기록 금지, 기존 근거 유지).
완전 동일 쌍은 Stage 12 CROSS 경로에 없으므로 오탐 없음(자기비교 실측 99.79 < 임계).
테스트: N407QualityWindowsTests 8/8(다구간 3 + 결함 감지 5).

## 4. false keeper preference 방어 확인 (next4 §121)

- Stage 12 프록시(resolution·bitrate)는 vmaf 미측정 → Unknown 차원 → **Hold(QUALITY_INCOMPLETE)** —
  프록시만으로 keeper 승격 없음(구조 확인)
- `UpscaleAssessor`(PRD §9.2): 정규화 디테일 점수 판정 — Suspected → **Conflict(UPSCALE_SUSPECTED)** REVIEW
- 실측: up-540p VMAF가 결함 포화라 "VMAF로 업스케일 검출" 검증은 이 빌드에서 불가 —
  프록시+upscale 판정 다층 방어가 실질 방어로 기록. 업스케일 디테일 점수 실측 검증은 후속 과제.

## 5. 한계 명시 (next4 §120-121)

1. **VMAF 절대 임계 사용 금지**: ref-1440p 사례 — 진짜 고해상도도 40.86. 참조가 진짜 고품질
   원본인지 모르면 절대 품질 순위/원본 단정 불가(실측으로 재확인).
2. **libvmaf 결함**: blurr·업스케일 쌍 포화 — 99.95 이상 fail closed로 방어, 근본 해결은
   ffmpeg/libvmaf 빌드 교체 또는 상류 수정 필요(별도 승인 사항).
3. **VFR**: fps=30 정규화에서 시간축 어긋남 → VMAF 28.27 붕괴. VFR 콘텐츠의 참조 비교는
   정렬 개선 전까지 Unknown 처리 성격.
4. **텍스트·게임 유사 장면**: testsrc2+drawtext는 저정보 경계 — 코퍼스 한계.
5. **측정 비용**: 1080p 60초 쌍당 5~9분 — 전 구간 측정은 대규모 아카이브에서 비현실적,
   다구간 샘플링(최대 3창×10s)으로 대표성 확보(구현 완료).
6. **오디오 클리핑**: volumedetect peak 0.0dB 감지 정상 — 오디오 품질 근거로 사용 가능.

## 6. 후속

- libvmaf 스코어링 한계: **빌드 무관 확정**(BtbN 비교) — 모델 한계이므로 상류(libvmaf) 대응 여부는 별도.
  대조 실험 CSV: `benchmarks/results/libvmaf-build-comparison-N408.csv`(4케이스×2빌드×4변인).
  BtbN 빌드는 검증용 별도 scratch에만 존재 — 실행 파일 교체 없음(라이선스: GPL 빌드·검증용 로컬 사용·배포 없음).
- pdq-review 및 VMAF 모델 버전 기록은 N4-05에서 연계
- 다구간 샘플링 임계(3창)는 실측 비용과 손상 검출율로 재조정 가능 — 현재 비용 상한 기반
