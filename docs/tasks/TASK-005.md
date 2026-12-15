# TASK-005: ADR 작성 — 권장 기술 스택 재검증

- 상태: **완료** (2026-12-15, ADR 상태는 "제안" — 사용자 승인 대기)
- 선행: TASK-001~004. PRD T003에 대응 (사용자 지시 6번)

## 목표

Phase 0 조사·실측 결과를 반영해 PRD §4.1 권장 조합을 재검증하고, 각 결정의 근거·대안·실패 시 fallback을 ADR로 기록한다.

## 허용 수정 범위

- `docs/adr/ADR-0001~0005`, `docs/tasks/TASK-005.md`

## 금지 항목

- ADR을 수락(Accepted) 상태로 표기 — 사용자 승인 전까지 "제안" 유지
- 코드·의존성 추가

## 산출물 및 검증

| ADR | 결정 | 검증 조건 (PRD T003: 근거·대안·fallback) |
|---|---|---|
| ADR-0001 재사용 전략 | 혼합 신규 개발, VDF 포크 배제(AGPL), Similario 조건부 PoC, 판정 파이프라인 자체 구현 | 근거=원문 검증, 대안 3건 기각 사유, fallback 2건 ✓ |
| ADR-0002 언어·GUI | C#/.NET 10 LTS + Avalonia MIT + MVVM, Rust 코어는 외부 프로세스만 | 근거=라이선스·LTS, 대안 4건, fallback(WPF) ✓ |
| ADR-0003 지문·시간 정렬 | PDQ 1차+pHash 보조+Chromaprint raw, vPDQ 의존성 제거, CPU 디코딩 기본+D3D11VA 조건부, 정규화 명시 고정 | 근거=실측 48회+원문, 대안 기각, fallback 3건 ✓ |
| ADR-0004 인덱스·저장 | C# 분할 버킷/역색인 우선 + SQLite WAL/segment, FAISS 후속 옵션 | 근거=규모 검산, INV-01 내장, fallback ✓ |
| ADR-0005 FFmpeg 빌드·라이선스 | 개발은 로컬 GPL 빌드, 배포는 LGPL 구성 빌드 기본안, Chromaprint LGPL 빌드, 버전·해시 고정 | 근거=빌드 구성 원문, 대안, fallback ✓ |

## 비고

- 모든 ADR은 `INV-01·03·04` 필터와 Phase 0 실측 결과(TASK-002/003)와 모순되지 않음을 확인.
- ADR 승인 시 수행할 후속: `third_party/` dependency lock manifest 작성 (버전·SHA-256).
