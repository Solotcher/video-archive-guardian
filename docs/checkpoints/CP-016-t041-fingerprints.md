# 체크포인트 CP-016: T041 Fingerprint providers 완료

- 일시: 2026-12-15 (KST)
- 상태: T041 완료 — PRD §20.2 검증 조건(PTS/normalization/cached chunks) 충족 (시간 기준: frame index×1/fps, version_id 기반 캐시)

## 완료 증거

1. **fpcalc v1.6.2 확정**: zip SHA-256 `B743...E874`, fpcalc.exe `1FFF...251E` — FFmpeg 기반 빌드(Lavc62.11.100, LGPL) 확인, FFTW3 아님. DEPENDENCIES.md 기록, `third_party/tools/` gitignore(바이너리 미커밋)
2. `AudioFingerprinter`: fpcalc `-raw -length` **명시 지정**(기본 120초 제한 회피 — PRD §7.2/TASK-002 확인), `FINGERPRINT=`/`FINGERPRINT1=` 파싱, DURATION 파싱, fingerprints 테이블 캐시(version_id 기반 — 스캔 버전 변경 시 자동 무효)
3. `VisualFingerprinter`: 16×16 gray → 2D DCT-II → 좌상단 8×8 저주파 → AC 중앙값 기반 64비트 pHash, frame index 기록, PopCount 해밍, 캐시
4. **dotnet test 실측: 실패 0 / 성공 85 / 전체 85** (Audio 3 + Visual 2 + Hamming 1 포함)
5. **실측 지식 문서화(중요)**:
   - fpcalc -raw 출력은 `FINGERPRINT=` (FINGERPRINT1이 아님 — 실측 오류 수정)
   - **Chromaprint 최소 분석 창 존재**: `-length 2` → "Empty fingerprint"(exit 2) 실측. 짧은 오디오는 지문 대신 Unknown 처리 필요(INV-01 일관)
6. 유사성 실험 시작점: 같은 콘텐츠 다른 해상도(testsrc2 320×180 vs 160×90) 해밍 평균 < 32, 다른 콘텐츠(testsrc2 vs smptebars) 평균이 그보다 큼 — **안전 threshold 아님, 실험 시작점**

## ADR-0003 순서 유지 명시

- 본 제공자의 pHash는 **베이스라인/실험용**(PRD §4.1) — 1차 지문 교체(PDQ C++ 어댑터, ThreatExchange pdq/cpp CMake 빌드)는 별도 TASK로 수행. ADR-0003 PDQ 1차 방침 유지.

## 재개 위치

- 다음: **T042** — candidate indexes (versioned index, bounded memory, recall vs brute baseline)
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
