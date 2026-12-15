# 체크포인트 CP-011: T020 ExactHash 완료

- 일시: 2026-12-15 (KST)
- 상태: T020 완료 — PRD §20.2 검증 조건(equality, mutation=size collision, 부분 해시 스킵) 충족

## 완료 증거

1. `ExactHasher`: 부분 해시(head/tail/middle 결합 SHA-256, PRD L2 "부분 해시는 증명 아님" — 다름 확정용), 전체 SHA-256(읽기 전용 스트림, cancellation, **pre/post identity** — 해시 중 변경 시 예외)
2. `ExactCandidateFinder`: 동일 size 그룹 → 부분 해시 bucketing → bucket 내 쌍만 전체 해시 → EXACT_BYTES edge(version_a<b 정규화, ordered). sha256 캐시(file_versions.sha256)+부분 해시 캐시(fingerprints) — 재실행 재계산 0건(증분)
3. **dotnet test 실측: 실패 0 / 성공 41 / 전체 41** (Domain 15 + Storage 11 + Scanner 8 + ExactHash 7)
4. 테스트 커버: equality(edge+sha256 기록), size collision(edge 0), 다른 크기 제외, 부분 해시 불일치로 전체 해시 스킵(통계), 해시 캐시 재사용, 취소 토큰, 전체 해시↔수동 SHA-256 일치
5. 구현 중 발견·수정: SizeGroups 반환 타입, exact pair 생성에서 version_id 복원 버그(version_a==version_b 발생), 튜플/char 캐스팅

## 안전 확인

- Temp 합성 파일만 사용, 파일 내용 변경 없음(읽기 전용 스트림)
- 전체 pairwise 금지 원칙 유지 — 비교는 동일 크기 그룹 내 bucket 한정 (PRD §7.3)

## 재개 위치

- 다음: **T021** — retention policy/dry-run exact (keeper/backup protection, JSON report)
- 병행 필요: fpcalc v1.6.2 확보
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
