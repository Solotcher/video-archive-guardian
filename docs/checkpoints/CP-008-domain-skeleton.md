# 체크포인트 CP-008: T010 Domain 골격 완료

- 일시: 2026-12-15 (KST)
- 상태: T010 완료 (PRD §20.2 "unit fixtures, no file mutation" 충족 — 순수 로직만)

## 완료 증거

1. .NET SDK 10.0.405 설치 (winget, 사용자 승인)
2. `VAG.sln` + `src/Archive.Domain` + `tests/Unit` 생성, 프로젝트 참조 연결
3. Domain 타입: `Interval`(반열림, 역전 금지), `IntervalSet`(병합·차집합·커버리지), `FileIdentity`(INV-05 기반 record), `VerifiedStatus`(3분할), `ReasonCode`(PRD 19종)
4. `dotnet build` 오류 0 — `dotnet test` **실패 0 / 성공 15 / 전체 15** (62ms, 실측 출력)
5. INV-01 대응 테스트 포함: `INV01_전체에서_검증된_구간을_빼면_Unknown_구간이_남는다`, `total이_빈_범위면_커버리지는_0이_아니라_측정불가_null이다`

## 안전 확인

- Domain은 파일시스템 접근 없음 (순수 로직) — M01 "no file mutation" 준수
- 테스트 중 실제 파일 미사용

## 재개 위치

- 다음: **T011** — SQLite schema, jobs, backup/migrations (T010 타입 위에서 구축, PRD §12.1 스키마 기반)
- 병행 필요: fpcalc v1.6.2(FFmpeg 기반 LGPL 빌드) 확보 → SHA-256을 third_party/DEPENDENCIES.md에 추가
- 재개 시 읽을 문서: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
