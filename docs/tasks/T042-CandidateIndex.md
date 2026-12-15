# TASK T042: candidate indexes

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD로 진행** — 테스트 먼저 작성 후 실패 확인 → 구현)
- 선행: T041 (완료). PRD §20.2 T042 — 검증: **recall vs brute baseline**, bounded memory
- 근거: PRD §7.3(밴드 분리 역색인·IDF·overflow·전체 pairwise 금지), M09(versioned index, top-K/overflow, incremental), sequential-thinking 설계 확정

## 목표

프레임 pHash의 밴드 LSH 역색인으로 버전 후보를 생성한다. brute-force baseline 대비 recall을 실측·기록한다(보장 없음을 명시).

## 허용 수정 범위

- `src/Archive.Application/CandidateIndex.cs`, `tests/Unit/CandidateIndexTests.cs`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 전체(다른 크기·전 버전) pairwise 비교
- overflow 밴드 관여 결과를 '고유 판정' 근거로 사용 금지 (PRD §7.3 — overflow는 미정보)
- 상한 없는 posting 성장 금지 (bounded memory)

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. 밴드 LSH: 64비트를 bands×width(기본 8밴드×8비트)로 분할 → 밴드 키 → posting list (version, frameIndex, hash)
2. `FindCandidates(hash, threshold, topK=20)`: 밴드 키 조회 → posting 순회 실해밍 비교 → 버전별 최소 해밍 집계 → top-K + overflow 플래그
3. hot key/overflow: 밴드당 posting 상한(기본 4096) 초과 시 overflow 마킹 — 관여 결과에 overflow=true(미정보 표시, 고유 판정 금지)
4. 증분: AddFrame 반복 호출 가능
5. 파라미터 설정 가능(bands, width, threshold) — 실험 시작점이며 안전 threshold 아님

## 검증 조건 (완료 판정, TDD)

RED→GREEN 확인 후 `dotnet test` 통과:
1. 동일 해시 → hamming 0 hit
2. threshold 이내 hit / 초과 미hit
3. brute-force baseline 대비 recall 실측 기록 (랜덤+인접 변형 해시 세트)
4. hot key overflow → overflow=true 기록, 상한 유지
5. 증분 add 동작
6. top-K 제한 동작
