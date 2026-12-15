# TASK T040: MediaWorker & resource scheduler

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인)
- 선행: T031 (완료). PRD §20.2 T040 — 검증: **bounded pipes, timeout, cancellation**
- 근거: PRD §5(격리 워커, 오류 전파 차단), M06(FFmpeg 버전 probe, bounded pipe, timeout, path injection 방지), M17(permit·pause/drain), §11.1(같은 물리 디스크 heavy reader 1개), §7.2(PCM 형식)

## 목표

FFmpeg/ffprobe를 **격리된 외부 프로세스**로 호출하는 MediaWorker와 디스크 그룹별 동시성을 제한하는 ResourceManager를 구현한다. 프레임·PCM 추출의 원시 데이터+시간 기준을 제공한다(T041 지문 어댑터의 입력).

## 허용 수정 범위

- `src/Archive.Application/`(MediaWorker·ResourceManager), `tests/Unit/`, `third_party/DEPENDENCIES.md`(로컬 ffmpeg 9.0.1 고정 반영 — 기존 기록 유지), 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 실제 사용자 미디어 접근 (테스트는 lavfi 합성 데이터만)
- 쉘 문자열 조합으로 인수 전달 금지 (ArgumentList만 — path injection 방지)
- unbounded 출력 수집 금지 (메모리 폭발 방지)
- 파일 쓰기 작업 금지 (워커는 읽기 전용)

## 핵심 동작 명세

1. `MediaWorker.ProbeFfmpeg()`: ffmpeg -version 파싱 → 버전 문자열. 미설치/이상 시 예외.
2. `MediaWorker.ExtractPcm(path, ct)`: `-ac 1 -ar 11025 -f s16le` raw PCM (PRD §7.2 baseline) — stdout bounded 수집
3. `MediaWorker.ExtractGrayFrames(path, fps, ct)`: `-vf fps=N,scale=16:16 -f rawvideo -pix_fmt gray` — 16×16 gray 프레임 연속, 프레임 크기 기준 bounded
4. 공통 실행기: ProcessStartInfo.ArgumentList, timeout(Kill entireProcessTree), cancellation(Kill), stdout 최대 크기 초과 시 Kill+예외, exit code 0 아니면 stderr 일부 포함 예외
5. `ResourceManager.AcquireAsync(diskGroup, ct)`: 전역 상한(기본 2) + 디스크 그룹별 상한(기본 1 — 같은 디스크 heavy reader 1개, §11.1). Lease dispose로 반납. `Drain()`: 일시정지 — 새 획득 대기/거부, 재개 가능.

## 검증 조건 (완료 판정)

`dotnet test` 통과:
1. ProbeFfmpeg가 버전 문자열 반환 (로컬 9.0.1)
2. ExtractPcm: lavfi sine 합성 오디오 → 비어 있지 않은 PCM, 길이 비율 합리적(±20%)
3. ExtractGrayFrames: testsrc2 합성 영상 → 프레임 수 = 예상(fps×duration ±1), 프레임 크기 256바이트
4. bounded: 최대 크기 초과 설정 → 오류(프로세스 종료)
5. timeout: 1ms timeout → 오류
6. cancellation: 즉시 취소 → OperationCanceledException
7. 존재하지 않는 파일 → 오류 (stderr 포함)
8. path injection: 한글·공백·특수문자 파일명 정상 처리
9. ResourceManager: 같은 그룹 동시 1개(두 번째는 대기), 다른 그룹 병렬, Drain 후 재개
