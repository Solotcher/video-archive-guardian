# 체크포인트 CP-015: T040 MediaWorker & ResourceManager 완료

- 일시: 2026-12-15 (KST)
- 상태: T040 완료 — PRD §20.2 검증 조건(bounded pipes, timeout, cancellation) 충족

## 완료 증거

1. `MediaWorker`: FFmpeg 격리 외부 프로세스 실행기
   - `ProbeFfmpeg` — 버전 파싱 (로컬 9.0.1-full_build 확인)
   - `ExtractPcm` — s16le mono 11.025kHz (PRD §7.2 baseline), `ExtractGrayFrames` — 16×16 gray @fps (frame index = 시간 기준, PTS 정밀 정렬은 T041 확장)
   - **bounded pipe**: stdout 상한 초과 시 오류(OutputTooLargeException, 프로세스 트리 Kill)
   - **timeout**: 폴링+KillTree(entireProcessTree), **cancellation**: 토큰 등록 Kill + OperationCanceledException 구분
   - **path injection 방지**: ArgumentList만 사용(쉘 조합 금지) — 한글·공백·특수문자 경로 온전 전달 테스트
   - stderr UTF-8 인코딩 지정, exit code≠0 시 stderr tail 포함 예외
2. `ResourceManager`: 전역 상한(2) + 디스크 그룹별 상한(1 — §11.1 heavy reader 1개), Drain/Resume(신규 차단, 기존 permit 작업 계속), Lease 중복 dispose 안전
3. **dotnet test 실측: 실패 0 / 성공 79 / 전체 79** (MediaWorker 8 + ResourceManager 7 포함)
4. 구현 중 발견·수정: `Process.WaitForExit(CancellationToken)` 오버로드 부재 → 폴링+Kill 방식, 취소 vs timeout 오류 분류 버그, stderr 인코딩

## 안전 확인

- 워커는 읽기 전용(파일 쓰기 없음), 테스트는 lavfi 합성 데이터만
- 도구 오류가 호출자를 종료시키지 않음 — 예외 전파만 (PRD §5 오류 전파 차단)

## 재개 위치

- 다음: **T041** — visual/audio fingerprint providers (PDQ 어댑터 + Chromaprint/fpcalc — **fpcalc v1.6.2 확보 선행 필요**)
- 재개 시: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `git log --oneline`
