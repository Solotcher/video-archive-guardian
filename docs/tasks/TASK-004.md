# TASK-004: 영상·오디오 지문, 부분 중복 탐지, 대용량 인덱싱 타당성 검토

- 상태: **완료** (2026-12-15)
- 선행: TASK-002 (오픈소스 검증), TASK-003 (디코딩 경로). PRD T001~T002의 지문·인덱스 부분에 대응 (사용자 지시 5번)

## 목표

PRD §7~§8, §11.2의 설계(지문 스택, 부분 중복 탐지, 후보 인덱싱)가 원문 검증·계산 검산으로 타당한지 확인하고, 미검증 항목을 명시한다.

## 허용 수정 범위

- `docs/research/fingerprint-indexing.md`, `docs/research/dependency-candidates.md`(audfprint 행), 위험 register

## 금지 항목

- 지문 알고리즘 실제 구현 착수 (Phase 0 금지)
- 실제 방송 원본 접근

## 산출물 및 검증

| 산출물 | 검증 |
|---|---|
| `docs/research/fingerprint-indexing.md` | PDQ/Chromaprint/Similario 사실이 TASK-002 원문 검증과 연결됨, PRD §11.2 규모 계산(14.4M 지문/576MB) 검산 일치, 미검증 항목 별도 명시 |
| audfprint 라이선스 | LICENSE 원문 webfetch로 직접 확인 → MIT |
| vPDQ 대체 방향 | R-13과 일치 (PDQ 프레임 해시 + VAG 자체 시간 정렬) |

## 주요 결론

1. 지문 스택 확정: PDQ(1차) + pHash(보조) + Chromaprint raw(오디오) + 3D-DCT(실험 대안). TMK·랜드마크는 초기 범위 제외.
2. fpcalc `-length` 기본 120초 제한(원문 확인) → 통합 시 명시 필수.
3. 부분 중복·구간 판정은 VAG 자체 시간 정렬 구현 필수 (vPDQ Windows 제약 + INV-01/03).
4. 인덱싱: C# 메모리 제어형 역색인 우선, FAISS는 규모 실측 후 옵션.
5. 주요 미검증: PDQ 해밍 분포 실측, Chromaprint 방송 도메인 판별력, Similario 어댑터 recall/offset, 경계 정밀도 — 합성 변형 셋 기반 측정은 구현 승인 후 수행.

## 비고

- 본 문서 초안은 TASK-003 커밋(410e1c0)에 포함되어 기록됨(작업 병행 중 커밋 단위 병합). 최종 갱신은 본 커밋에 포함.
