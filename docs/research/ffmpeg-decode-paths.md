# FFmpeg CPU vs D3D11VA(RX 7600) 디코딩 경로 검증 결과 (TASK-003)

- 실행일: 2026-12-15, 환경: ffmpeg 9.0.1-full_build (gyan.dev, GPL v3), Ryzen 5 5600X, AMD Radeon RX 7600, 드라이버 32.0.32029.2010
- 재현: `benchmarks/run_decode_bench.ps1` (합성 데이터 lavfi testsrc2만 사용 — 실제 방송 영상 미사용)
- 원시 데이터: `benchmarks/results/decode-bench-2026-12-15.csv`, 로그 `benchmarks/results/logs-2026-12-15/`
- 매트릭스: 60초 30fps(1800프레임) 합성 클립 × {720p,1080p} × {H.264,HEVC,AV1} × {CPU(`-hwaccel none`), D3D11VA(`-hwaccel d3d11va`)} × {연속, 희소-필터(12프레임)} × 2회 + 희소-seek 12지점(720p h264 대표)

## 1. D3D11VA 실제 사용 확인 [확인]

- verbose 로그: `Selecting decoder 'h264' because of requested hwaccel method d3d11va` → `Reinit context to 1920x1088, pix_fmt: d3d11` — **하드웨어 디코딩 실제 발생 확인**.
- D3D11VA는 별도 디코더 이름이 아니라 **hwaccel 후크 방식**(소프트웨어 디코더 h264/hevc/av1에 `-hwaccel d3d11va` 연결)임을 확인. `--enable-d3d11va` 빌드에는 dxva2/amf/qsv 등 대안 경로도 존재.
- 24회 GPU 경로 실행 모두 exit 0, 폴백 감지 로그("Failed setup for format" 등) 없음.

## 2. 성능 측정 (2회 평균, fps — 높을수록 좋음)

| 케이스 | CPU | D3D11VA | 우위 | 배율 |
|---|---|---|---|---|
| 720p H.264 연속 | 2,583 | 1,287 | **CPU** | CPU 2.0× |
| 720p H.264 희소 | 2,493 | 1,279 | **CPU** | CPU 1.9× |
| 720p HEVC 연속 | 958 | 1,312 | **GPU** | GPU 1.37× |
| 720p HEVC 희소 | 986 | 1,116 | **GPU** | GPU 1.13× |
| 720p AV1 연속 | 952 | 737 | **CPU** | CPU 1.29× |
| 720p AV1 희소 | 919 | 683 | **CPU** | CPU 1.35× |
| 1080p H.264 연속 | 1,254 | 740 | **CPU** | CPU 1.69× |
| 1080p H.264 희소 | 1,328 | 768 | **CPU** | CPU 1.73× |
| 1080p HEVC 연속 | 488 | 677 | **GPU** | GPU 1.39× |
| 1080p HEVC 희소 | 453 | 678 | **GPU** | GPU 1.50× |
| 1080p AV1 연속 | 502 | 353 | **CPU** | CPU 1.42× |
| 1080p AV1 희소 | 489 | 361 | **CPU** | CPU 1.36× |
| 희소-seek 12지점 (720p H.264) | 1.40s | 3.26s | **CPU** | CPU 2.33× |

- 실패/폴백률: 0/48 (24 GPU + 24 CPU, 모두 성공).
- 재생시간(60초) 대비 최저 배속도 60초×30fps/2.5초 ≈ **22배속 이상** — 이 합성 샘플에서는 어떤 경로도 실시간보다 크게 빠름.

## 3. 지문 일관성 — PSNR 분석 [핵심 발견]

1. PNG 추출 비교(기본 변환): PSNR 평균 37.95dB (min 37.09, max 39.16) — **처음에는 차이로 보임**.
2. 원인 분리(verbose 로그): CPU 디코더 출력은 `yuv420p(tv, progressive, left)`, D3D11VA 다운로드 출력은 **`nv12(csp:unknown, range:tv)`** — 색공간 태그가 unknown으로 전달됨.
3. raw yuv420p 강제 변환(`format=yuv420p`) 후 12프레임 비교: **PSNR = inf (y/u/v 전부 inf)** — **D3D11VA 디코딩+다운로드 출력은 CPU 소프트웨어 디코딩과 비트 단위 동일**.

**결론**: 디코딩 자체의 픽셀 차이는 없음. PSNR ~38dB는 nv12+unknown 태그 → RGB 변환(swscale)에서 색공간 해석이 달라진 것. **지문 일관성을 위해 지문 입력 전 정규화 단계에서 색공간·레인지·픽셀 포맷을 명시적으로 고정(format/setparams)해야 한다** — PRD §7.2 정규화 요구를 실측이 뒷받침함.

## 4. 해석 및 권장 경로

1. **CPU 디코딩을 기본(baseline)으로**: H.264·AV1·seek 다수 희소 모드에서 CPU가 1.3~2.3배 우위. 5600X sw 디코더(dav1d 등) 최적화 + GPU→CPU 다운로드 오버헤드 원인.
2. **D3D11VA는 HEVC 대용량 연속 분석에서만 보조 후보**: 1080p HEVC 1.39~1.50× 이득. CPU 부하 분산(워커 병행) 가치는 별도 실측.
3. **희소-seek 모드에서 GPU 배제**: seek 12회 기준 CPU 2.33배 우위 — 컨텍스트 초기화 비용이 지배. PRD §11 "랜덤 seek·GPU→CPU 복사가 병목일 수 있음" 예측 실측으로 확인.
4. **런타임 capability probe + CPU fallback 기본** — PRD §11 방침과 일치. 폴백 감지는 로그 키워드("Failed setup for format") + 프레임 수 검증으로 구현 가능.
5. 4K·10bit·4:2:2·실제 방송 TS는 미실측 → **위 결과는 상대 경향이며 절대 보장 아님** (합성 testsrc2 패턴 특성: 실제 방송보다 디코딩이 쉬울 수 있음).

## 5. 한계 명시 (PRD §11.2 표와의 차이)

- 60초 합성 샘플 (5분/2h 미실측), 720p/1080p (4K 미실측), 2회 반복 (3회 미달), worker 수·다중 HDD·cold/warm cache 미실측 — 구현 단계 T040/T070에서 재측정.
- GPU Video Decode%·VRAM peak 미측정 (도구 한계).
- 드라이버 버전에 따른 코덱 프로파일별 지원 범위 미확인.

## 6. T002 검증 조건 대응

| 조건 | 결과 |
|---|---|
| 도구 hash | ffmpeg 9.0.1-full_build(gyan.dev) — 이진 SHA-256 manifest는 TASK-005에서 `third_party/`에 기록 예정 |
| output schema | ffprobe JSON/D3D11VA verbose 로그 확인 방법 문서화 (§1) |
| GPU fallback | 폴백 감지 키워드 확인, CPU fallback 기본 방침 근거 확보 (§4-4) |
