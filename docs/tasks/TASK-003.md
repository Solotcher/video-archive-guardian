# TASK-003: FFmpeg CPU vs D3D11VA(RX 7600) 디코딩 경로 검증

- 상태: 진행 중
- 선행: TASK-000~002 (완료). PRD T002에 대응 (사용자 지시 4번)
- 근거: PRD §11 GPU·I/O·성능, §11.2 PoC 표, T002 검증 조건(도구 hash, output schema, GPU fallback)

## 목표

1. 로컬 ffmpeg 9.0.1(gyan.dev full)의 D3D11VA 디코더 지원 범위 확인 (H.264/HEVC/AV1)
2. **합성 데이터**로 CPU 소프트웨어 디코딩 vs D3D11VA 하드웨어 디코딩을 동일 조건에서 측정
3. 희소 샘플링(지문용)과 연속 디코딩 두 경로의 상대 비용 비교
4. GPU 디코딩 출력과 CPU 디코딩 출력의 일관성(PSNR) 확인 — 지문 일관성 근거
5. GPU 실패/폴백 시 판정 기준과 CPU fallback 기본 방침 근거 확보

## 허용 수정 범위

- `docs/tasks/TASK-003.md`, `docs/research/ffmpeg-decode-paths.md`, `benchmarks/` 하위 스크립트·결과 문서
- `benchmarks/data/` 하위 **합성** 미디어 생성 (gitignore로 커밋 차단)
- TEMP 기반 임시 파일 사용 가능

## 금지 항목

- **실제 방송 원본 영상의 읽기·수정·이동·삭제 금지** — PoC 데이터는 lavfi 합성 패턴만 사용
- 시스템 설정 변경 (드라이버, 하드웨어 가속 전역 설정 등) 금지
- 프로그램 구현(모듈 코드 작성) 금지 — PoC 스크립트만
- 측정 실패를 성공으로 기록 금지 (PRD §20.3.2)

## 측정 매트릭스 (PRD §11.2 표의 최소 축소판 — 한계 명시)

| 항목 | 이번 PoC | PRD 전체 표와의 차이(한계) |
|---|---|---|
| 해상도 | 720p, 1080p | 4K 미실측 (후속) |
| 코덱 | H.264, HEVC, AV1 | TS 컨테이너/특수 프로파일 미실측 |
| 샘플 길이 | 60초 합성 (30fps, 1800프레임) | 5분/2h 실측 아님 — 절대 수치 아닌 상대 비교용 |
| 모드 | 연속 디코딩, 희소-필터(12프레임), 희소-seek(대표 1케이스) | worker 수·다중 HDD·cold/warm cache 미실측 (구현 단계 과제) |
| 반복 | 2회 (평균) | 3회 미달 — 표기 |
| 기록 | wall time, frame/s, 배속, 실패/폴백, PSNR | GPU Video Decode%·VRAM peak 미측정 (도구 한계) |

## 검증 조건 (완료 판정)

1. D3D11VA 디코더 목록이 문서화됨 (`ffmpeg -decoders` 원문)
2. 합성 데이터 생성 성공 (3코덱×2해상도, 생성 로그·파라미터 기록)
3. CPU/D3D11VA 각 경로의 연속·희소 측정 결과 표 존재 — 실패 항목은 실패로 기록
4. D3D11VA 사용 확인 로그 보존 (hwaccel 초기화 여부)
5. PSNR 비교 결과 (대표 1케이스) 기록
6. 결론: 경로별 권장(기본/보조/미채택)과 fallback 규칙이 문서화됨

## 재현 명령

`benchmarks/run_decode_bench.ps1` 실행 (합성 데이터 생성 + 측정 자동화). 생성 데이터는 `benchmarks/data/`에만 저장.
