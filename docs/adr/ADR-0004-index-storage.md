# ADR-0004: 후보 인덱스 및 저장소

- 상태: **제안** (Phase 0 보고 후 사용자 승인 시 수락)
- 날짜: 2026-12-15 | 근거: `docs/research/fingerprint-indexing.md` (TASK-004), PRD §7.3, §12

## 맥락

수만 파일 규모의 지문 인덱싱과 메타데이터·증거 저장 방식을 결정해야 한다. PRD §11.2 검산: 10k 파일×2h, 5초 간격 → 14.4M 프레임 지문, raw 최소 576MB; 밴드 역색인 posting은 수배 이상.

## 결정

1. **저장**: SQLite + Microsoft.Data.Sqlite. DB는 로컬 SSD, WAL + single writer queue + safe journal(synchronous=FULL). 대형 binary(지문 blob)는 append-only segment 파일 + 원자적 manifest (PRD §12 설계 유지).
2. **후보 인덱스**: 초기 **C# 메모리 제어형 분할 버킷/역색인** — (a) PDQ 256비트를 K밴드로 분할한 inverted posting, (b) IDF 가중치(공통 인트로·BGM 키 저가중), (c) posting 상한 + overflow 기록(상한 초과를 고유로 표시 금지 — INV-01), (d) 동일 길이 fast path 분리.
3. **FAISS(CPU binary, MIT)는 규모 실측(10k~50k) 후 옵션** — C# 연동(P/Invoke) 부담 때문에 초기 도입하지 않음.
4. 오디오 랜드마크 인덱스는 초기 범위 제외 (Chromaprint raw 시간창 비교로 시작).

## 근거

- 규모 계산 검산 일치 (TASK-004 §4): SQLite posting 오버헤드 "수배" 주장 타당 → blob 분리 설계 필요성 확인.
- INV-01: 후보 생성 누락·overflow를 고유로 오인 금지 — 인덱스 설계에 정책 내장.

## 대안 (기각·보류 이유)

- 초기 FAISS 도입: 의존성·연동 비용 대비 이점 미실측 — 보류.
- 인덱스 전체 SQLite 저장: posting 수십 GB 가능성 — segment 분리로 완화.
- 전쌍(pairwise) 비교: 10k 파일 ≈ 5천만 쌍 — 금지(PRD §7.3) 유지.

## 실패 시 fallback

- C# 역색인이 메모리/속도 목표 미달 시: FAISS IVFB binary index 도입(ADR 개정).
- SQLite blob 병목 시: 지문 저장을 전용 segment + LMDB류 대안 검토.
