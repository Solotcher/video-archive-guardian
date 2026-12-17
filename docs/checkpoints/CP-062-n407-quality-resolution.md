# CP-062 — N4-07 실해상도 품질 측정 보강 (2026-12-17)

> next4.md §3 N4-07. 시작 HEAD `9cbf06a`. **커밋 금지 유지 — 사용자 승인 대기(N4-02분·N4-07분).**

## 완료 내용 (TDD)

- **다구간 샘플링(N4-07 §120)**: `QualityMeasurer`가 VERIFIED 최장 구간을 10s 창으로 균등 분할,
  최대 3창(`MaxWindows`) 창별 VMAF 측정. `params.windows`(startUs/endUs/vmaf)로 분석 범위 표시,
  `measured.vmaf`는 창별 최소값(가장 나쁜 구간 — 보수적 요약). 기존 단일 구간 필드
  (segmentStartUs/EndUs)는 첫 창 유지 — P1015 호환. RED 3/3 재현(30s 런이 1창 — windows 부재) →
  `SplitWindows` 구현 → GREEN 3/3. 10s 이하 런은 단일 창 유지.
- **libvmaf 스코어링 결함 식별 + 방어(fail closed)**: 실측에서 blur·up-540p 쌍의 VMAF
  99.73~100.000000 포화 재현(내부 psnr_y 34.4/36.4dB — 명백한 픽셀 차이). 교차 검증:
  ffmpeg psnr 25.5~32dB, crf23 정상 쌍(psnr_y 44.5dB → VMAF 94.5~98.9, adm2 0.988),
  결함 쌍 adm2 1.13 이상치, libvmaf 자체는 smptebars/testsrc2 0.0·자기비교 99.79로 정상.
  결론: ffmpeg 9.0.1 동봉 libvmaf(v0.6.1) 스코어링 결함. `VmafIsDefect(vmaf >= 99.95)` —
  결함 지문은 측정 실패 처리(행 기록 금지). 완전 동일 쌍은 Stage 12 CROSS 경로에 없어 오탐 없음.
  RED(미정의 컴파일 실패) → GREEN, N407 8/8.
- **실해상도 코퍼스 + 실측**: `benchmarks/create_quality_corpus.ps1` — 1080p/1440p·30/60fps·
  H.264/HEVC/AV1·재인코딩/업스케일/프레임드롭/VFR/블러/오디오클리핑/텍스트장면 13종(seed 고정 재현,
  anoisesrc seed=42). 12쌍 실측 CSV(`benchmarks/results/quality-corpus-N407.csv`), 쌍당 305~544초.
- **실측 보고**: `docs/research/N407-quality-measurement.md` — 결함 재현·교차 검증·한계·
  false keeper preference 방어 구조.

## 주요 실측 결과

| 시나리오 | 결과 |
|---|---|
| 진짜 1440p vs 1080p 원본 | VMAF 40.86 — **다운스케일 비교에서 진짜 고해상도가 낮게 나옴 → "VMAF 절대 임계로 원본 단정 금지" 실측 사례** |
| audio-clip (+9dB) | peak 0.0dB(원본 -0.8) — 오디오 클리핑 감지 정상 |
| vfr | VMAF 28.27 — fps=30 정규화에서 시간축 어긋남, VFR 측정 한계 |
| framedrop | 53.50 — 감지 정상 |
| crf35 | 89.70 + 블록 168(원본 95) — 감지 정상 |
| up-540p·blur | **결함 포화(방어: fail closed)** |
| hevc/av1 | 98.5 — 코덱 무관성 |

## 기존 판정 유지/정정

- Stage 12 프록시(resolution·bitrate)만으로 keeper 승격 없음 — Unknown 차원 → Hold(QUALITY_INCOMPLETE),
  UpscaleAssessor Suspected → REVIEW(UPSCALE_SUSPECTED). up-540p VMAF 실측은 결함으로 불가 —
  프록시+upscale 다층 방어가 실질 방어(후속: 업스케일 디테일 점수 실측).
- 160×90 VMAF 절대값 한계(P1015 shortcut) → 실해상도에서도 **절대 임계 사용 금지 확정**(1440p 사례).

## 다음 세션 재개 위치

1. **N4-04 잔여** — 지문 10만/100만 검색 부하 실측(합성 지문 행: 무작위/반복/검정/편향 + recall 검증).
   1000만은 자원 상한 시 BLOCKED 기록.
2. **N4-08** — RGA-002 단독 반복 20회 실측(Win32Error 기록), RGA-006/007은 전용 scratch 필요 시 BLOCKED.
3. **N4-03 중간 삽입** — Stage 8/9 설계 변경 사용자 결정 대기(CP-060 옵션 (a)).
4. **N4-05/06** — PDQ 실험·비교 재생은 외부 패키지 승인 대기.

## 세션 상태

- HEAD = 9cbf06a = origin/main. 미커밋: N4-07분(QualityMeasurer·N407 테스트·코퍼스 스크립트·
  CSV·실측 보고·CP-062·STATUS).
- 테스트: N407 8/8, P1015/P1013 60/60 — 전체 회귀 실행 중(결과는 보고에 기재).
- RGA-002 간헐 1회 재현(전체 회귀 1차 — 알려진 위험, 단독 통과).
