# CP-058 — N4-01 스캔 비선형 병목 해소 (2026-12-17)

> next4.md §3 N4-01. 시작 HEAD `cfa0635`(CP-057 미커밋 포함). **자동 커밋 금지(next4 §1.7) — 사용자 승인 대기.**

## 원인 실측(AUDIT-003 후속 — EXPLAIN QUERY PLAN 실측, N401ScanDiagTests)

| # | 원인 | 관측 |
|---|---|---|
| 1 | files.fs_file_id **단독 조회** — 복합 인덱스(volume_id, fs_file_id) 우회 | `SCAN files USING COVERING INDEX idx_files_volume_fsfile` — 파일당 files 전체 인덱스 스캔 → **O(N²)** |
| 2 | paths.file_id 인덱스 부재 — link_count 갱신·seen_generation 갱신 | `SCAN paths` — 파일당 paths 전체 스캔 |
| 3 | synchronous=FULL + autocommit — 파일당 쿼리마다 fsync | 파일당 6~8쿼리 × 5만 = fsync 폭증 |

## 개선(GREEN)

1. `UpsertFile` 조회에 volume_id 조건 추가 → 복합 인덱스 **SEARCH** 전환(새 인덱스 불필요) —
   `SEARCH files USING COVERING INDEX idx_files_volume_fsfile (volume_id=? AND fs_file_id=?)` 실측.
2. **idx_paths_file(paths.file_id) 가산 마이그레이션** — `CREATE INDEX IF NOT EXISTS`(next4 §2 최소
   가산 허용, DROP INDEX로 롤백) → `SEARCH paths USING COVERING INDEX idx_paths_file` 실측.
3. **스캔 단일 원자 트랜잭션** — 파일당 autocommit fsync 제거. 취소 시 롤백 + generation 미확정 →
   missing 오판 없음(next4 §63 배치 원자성·오판 방지 요구 충족). Ruling: 배치 500 단위 커밋 대신
   스캔 단일 원자 트랜잭션 채택 — 구현 단순·취소 안전·재사용은 다음 스캔의 지문/버전 캐시로 대체.
4. 테스트: 관측→개선 검증 전환(N401ScanDiagTests — SEARCH/SCAN 단언), Scanner 회귀(P1010·Ga005) 통과.

## 전후 실측 비교(동일 fixture·동일 환경, warm)

| 규모 | 생성 | 스캔(이전) | 스캔(이후) | 개선 | 중복 탐색(이전→이후) | 정확 중복 |
|---|---|---|---|---|---|---|
| 1만 | 9.8→10.4s | 75.6s | **8.9s** | 8.5배 | 41.7s→**10.4s** | 499/499 ✓ |
| 5만 | 48.2→49.3s | **1508.4s(25.1분)** | **216.2s(3.6분)** | **7.0배** | 545.5s→**43.6s** | 999/999 ✓ |

SHA-256 불변(테스트 데이터 — FilesUnchanged 검증은 코퍼스, 부하 fixture는 크기·정답 대조).

## 목표 판정

- **5만 스캔 5분 이하**: 달성(3.6분) ✓
- **기존 대비 3배 이상 개선**: 달성(7.0배) ✓
- **파일 5배 증가 시 시간 증가 ≤7.5배**: **미달(1만 8.9s → 5만 216.2s = 24.3배)** — 원인: 파일당
  고정 디스크 I/O(ReadHead 512B + FILE_ID_INFO = 파일당 2회 I/O)가 잔여 병목. 소프트웨어 잔여
  한계이며 병렬화(N4-02 ResourceManager 물리 HDD당 읽기 1)가 후속 처리. 기능 생략 없음.
- 회귀: `Category!=Load` **380/380 → 374에서 증가 후 380**(Audit004 6건·N401 2건 추가 포함,
  exit 0), RGA002 단독 4/4. 부하(Category=Load) 2/2 — **커밋은 사용자 승인 대기**(next4 §1.7).

## 한계·다음 카드

- 잔여 비선형은 디스크 I/O 바운드 — 병렬화는 N4-02 ResourceManager 연결에서 처리.
- 다음 카드: **N4-02** Stage 4 분석 분류·예약 연결(세션 한도 시 카드 경계 중단).
