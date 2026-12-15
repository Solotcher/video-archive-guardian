# 로컬 검증 환경 확인 (TASK-002 진행 중 부수 확인 — TASK-003 입력)

- 확인 일시: 2026-12-15
- 방법: `ffmpeg -version`, `Get-CimInstance Win32_VideoController` (읽기 전용 조회, 시스템 변경 없음)

## 확인 결과

| 항목 | 값 | 비고 |
|---|---|---|
| ffmpeg | 9.0.1-full_build-www.gyan.dev | PATH에 있음. gcc 16.1.0 (MSYS2) |
| ffprobe | PATH 존재 (ffmpeg 동일 패키지) | TASK-003에서 상세 확인 |
| 빌드 구성 | `--enable-gpl --enable-version3 --enable-static` | **GPL v3 빌드** — 재배포 시 GPL 의무 발생, 내부 사용은 무관 |
| D3D11VA | `--enable-d3d11va` 활성 | 하드웨어 디코딩 경로 사용 가능 |
| AMF | `--enable-amf` 활성 | AMD 하드웨어 경로 추가 후보 |
| dxva2 | `--enable-dxva2` 활성 | 구형 경로 (비교 대상 아님) |
| Chromaprint | `--enable-chromaprint` 활성 | FFmpeg 내장 오디오 지문 사용 가능 |
| VMAF | `--enable-libvmaf` 활성 | 참조 품질 평가 사용 가능 |
| 기타 주요 디코더 | dav1d(AV1), libx264/x265, svtav1, aom 등 | 방송 포맷 커버리지 양호 |
| GPU | AMD Radeon RX 7600 | WMI AdapterRAM 표시 4GB는 32비트 WMI 한계(실물 8GB) |
| GPU 드라이버 | 32.0.32029.2010 | AMD 드라이버 버전 번호 체계 (WDDM 형식) |

## TASK-003에 대한 함의

1. **합성 데이터 실측 PoC가 가능하다**: ffmpeg이 이미 설치되어 있어 테스트 패턴 생성(lavfi) → CPU 디코딩 vs D3D11VA 디코딩 측정을 합성 데이터로 수행 가능. 실제 방송 영상 불필요.
2. **라이선스 기록 필요**: 현재 설치된 gyan.dev "full" 빌드는 GPL v3 구성. VAG가 이 빌드를 번들 배포하면 GPL 의무를 검토해야 하며, 배포 전략(예: LGPL 구성 빌드 선택 또는 GPL 준수 배포)을 ADR에서 결정해야 함 (TASK-005).
3. **버전 고정**: 9.0.1 + 빌드 출처(gyan.dev full)를 manifest에 기록하고, PoC 결과는 이 버전에 한정해 해석한다.
4. ffprobe 정확한 버전, D3D11VA 디코더 목록(`-decoders`에서 h264_d3d11va 등)은 TASK-003에서 확인.

## 미확인 (TASK-003에서 검증)

- D3D11VA 실제 디코드 성공률 (코덱별 H.264/HEVC/AV1)
- GPU→CPU 전송 비용, seek 성능
- 드라이버 버전 대비 코덱 프로파일 지원 범위 (10bit, 4:2:2 등)
