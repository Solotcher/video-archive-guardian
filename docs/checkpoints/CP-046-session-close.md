# CP-046 — 세션 종료 시점 (P1-013 Stage 2 연결 + Ga003 레이스 긴급 기록, 2026-12-17)

## ⚠️ 다음 세션 최우선 (미완료 — 이번 세션 시도 중 구조 복잡도로 보류)

**Ga003 동시 복구 레이스**(단독 3/5 재현): Restore의 예약(조건부 UPDATE)·검증·이동·확정을
`BEGIN IMMEDIATE`(BeginTransaction Serializable) 단일 트랜잭션으로 원자화해야 함.
주의: InsertJournal·FinalizeRestore가 각자 내부 트랜잭션을 열므로 외부 tx로 통합 시 중첩 BEGIN 오류 발생 —
tx를 매개변수로 전달하도록 구조 변경 필요. 이번 세션은 시도 후 원복(7bec7e2 상태 정상).

- 테스트: 301/301 (건너뜀 0)
- HEAD: fba24a3 = origin/main (동기화 실측)

## 다음 세션 재개 위치 (next3.md §14)

1. **P1-013 Stage 2**: FFprobe 메타데이터·실제 트랙 추출 — MediaWorker에 ffprobe 래퍼 추가 후
   AnalysisPipeline Stage 3 앞에 연결(합성 영상은 ffmpeg로 생성 가능 — `ffmpeg -f lavfi -i testsrc`).
2. 이후: Stage 6(오디오 지문, Chromaprint — fpcalc 확보 필요) → Stage 7~11 → Stage 12 품질 연결.
3. 병행: RGA-002 rename PoC 백신 간섭 플레이크(간헐, 진단 throw 있음), RGA-007 실물리 볼륨.

## 세션 상태

- STATUS.md: tests 301/0/0 기록됨(이전 업데이트)
- 변경 완료분은 모두 커밋·푸시됨 — 작업 트리 깨끗함
