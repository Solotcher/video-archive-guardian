# TASK T070: large corpus benchmark / stress

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **sequential-thinking 설계 확정**)
- 선행: T061 (완료). PRD §20.2 T070 — 검증: **10k/50k, resource cap report**
- 근거: PRD §11.2 규모 계산(10k×2h → 14.4M 지문), §17.2 스트레스, M18 Diagnostics(versioned metrics)

## 목표

10k~50k 합성 규모의 인덱스·DB 실측 성능을 측정해 보고서로 남긴다. **24h soak은 이번 세션에서 미실측**으로 명시하고 재현 스크립트를 제공한다.

## 허용 수정 범위

- `benchmarks/ScaleBench/`(신설 콘솔 프로젝트 — 소스는 커밋), `benchmarks/results/`(실측 출력), `docs/research/scale-bench.md`, VAG.sln, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 실제 사용자 파일·DB 접근 금지 (합성 데이터만, Temp DB)
- 미실측 항목을 실측처럼 기록 금지 (24h soak — PRD §20.3.2)
- 성능 수치를 보장으로 표기 금지 — 실측 환경·조건 명시

## 측정 항목 (sequential-thinking 설계 확정)

1. CandidateIndex: 10k 버전 × 10 프레임(100k 해시) 삽입 wall time + GC 메모리 증가량
2. 조회 성능: 100 쿼리 평균 응답(해밍 threshold 12), brute-force 전체 스캔 대비 속도비
3. hot key 상태: 8밴드×8비트에서 밴드 키당 평균 posting 수(예상 ~390 — 상한 4096 이내 확인)
4. SQLite: file_versions 10k rows 배치 삽입 시간 + 조회 시간 + DB 크기, 50k 확장
5. ResourceManager: 동시 2 상한 유지 확인(경량)
6. 24h soak: 미실측 명시 + 재현 스크립트 제공

## 검증 조건 (완료 판정)

1. ScaleBench 실행 성공(10k) — 결과 파일 존재
2. docs/research/scale-bench.md — 실측치·환경·한계·예측 대조 기록
3. 24h soak 미실측 명시 + 스크립트 제공
4. 기존 테스트 143개 회귀 없음
