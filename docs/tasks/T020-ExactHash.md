# TASK T020: ExactHash & exact candidates

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T012 (완료). PRD §20.2 T020 — 검증: **equality, mutation, size collision**
- 근거: PRD §6 L2(동일 크기 그룹 → 부분 해시 → SHA-256 전체; 부분 해시는 증명 아님), §14.2(exact: SHA-256 후 엄격 모드 바이트 비교 확정), M04(cancellation, pre/post identity, 같은 크기 후보만 전체 해시)

## 목표

동일 크기 그룹 내에서 부분 해시로 걸러내고 SHA-256 전체 해시로 EXACT_BYTES 관계를 확정한다. 해시는 읽기 전용 스트림으로 계산하며 파일이 중간에 변경되면 실패한다(pre/post identity).

## 허용 수정 범위

- `src/Archive.Application/`(ExactHasher·ExactCandidateFinder), `tests/Unit/`, `src/Archive.Storage/DatabaseSchema.cs`(인덱스 추가 시), 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 실제 사용자 파일 접근 (테스트는 Temp 합성 파일만)
- 부분 해시 일치를 exact 확정으로 사용 금지 (PRD L2: 부분 해시는 증명 아님)
- 전체(다른 크기 포함) pairwise 비교 금지 — 동일 크기 그룹 내에서만

## 핵심 동작 명세

1. `ExactHasher.ComputePartial`: head·tail·middle 청크 결합 SHA-256 (읽기 전용 스트림, cancellation 지원)
2. `ExactHasher.ComputeFull`: SHA-256 전체 — 계산 전후 (size, mtime) 재확인(pre/post identity), 불일치 시 예외
3. `ExactCandidateFinder.FindCandidates`:
   - file_versions를 size별 그룹핑 → 그룹 크기 1 제외
   - 그룹 내 부분 해시 bucketing → bucket 내 쌍만 전체 해시(캐시: file_versions.sha256 재사용)
   - 전체 해시 동일 → candidate_edges에 EXACT_BYTES edge(version_a<b 정규화, 중복 스킵)
   - 해시 결과 저장: file_versions.sha256 + fingerprints(sha256-partial)
4. 부분 해시가 다르면 전체 해시 스킵 — 스킵 통계를 결과에 기록

## 검증 조건 (완료 판정)

`dotnet test` 통과:
1. 동일 내용 2파일 → EXACT_BYTES edge 1개, sha256 기록
2. 동일 크기 다른 내용(size collision) → edge 0건
3. 다른 크기 → 그룹화 제외
4. 앞부분만 다른 2파일 → 부분 해시 불일치로 전체 해시 스킵(통계 확인)
5. 재실행 시 해시 캐시 재사용(재계산 0건)
6. 취소 토큰 전달 시 OperationCanceledException
7. Temp 파일만 사용, 파일 내용 변경 없음
