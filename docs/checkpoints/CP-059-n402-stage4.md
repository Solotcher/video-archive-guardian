# CP-059 — N4-02 Stage 4 분석 분류·예약 연결 완료 (2026-12-17)

> next4.md §3 N4-02. 시작 HEAD `03c584d`. **자동 커밋 금지(next4 §1.7) — 사용자 승인 대기.**

## 완료 내용 (TDD — RED(컴파일/동작 실패) → GREEN, 테스트 6건)

- **`Stage4Scheduler`**(신규) — Stage 3 정확 중복 + Stage 2 메타데이터 결합 → Stage 5/6 지문 작업 예약·실행:
  - **정확 중복 그룹 대표 지문 공유**: EXACT_BYTES(SHA-256 전체 검증) 연결요소를 union-find로 구성,
    대표 1개만 계산하고 지문 행을 멤버 버전에 복제(`CopyFingerprints` — PK 충돌 무시 멱등). 각 버전의
    경로·근거는 별도 유지. 대표 계산 실패 시 접근 가능한 다음 멤버로 **재선정**, 전부 실패면 그룹 HOLD.
  - **JobStore 예약**: 멱등 키 = `버전|visual:알고리즘:paramsHash|audio:알고리즘|mode`. JobStore에
    `TryAcquireLeaseByIdempotencyKey`(QUEUED/만료 RUNNING 획득 — 다른 worker 유효 lease 보유 시 스킵)와
    `ResetToQueued`(취소 복원) 추가. 완료(Succeeded)는 지문 행 저장 성공 이후에만 기록.
  - **ResourceManager 게이트**: AcquireAsync("shared") — 매핑 불명 시 전역 2 보수적 공유, 순차 실행
    (무제한 Task 금지). per-disk 매핑은 N4-09 자원 설정 범위.
  - **재선정/부분 실패**: 대표 파일 부재 시 다음 멤버, 오디오 없는 영상은 영상 지문만 저장되고 job은
    FAILED(부분 증거를 완료로 처리하지 않음 — Stage 8 NoEvidence 처리와 정합).
- **파이프라인 연결**: AnalysisPipeline의 Stage 5/6 per-file 루프를 Stage4Scheduler로 교체,
  `failed += stage4.Failed`. Stage 7 이후 경로(후보 검색·교차·정렬·커버리지) 무변경 — 완료 지문만 노출.
- **실측**: 100→10개 복사본에서 Completed 1·Shared 9·지문 존재 10버전, 재실행 Reused 1(계산 0),
  대표 삭제 후 재선정, 취소→QUEUED 복원→재실행 완료, 변경 파일 재스캔→새 작업, job FAILED 상태 기록.

## 판정·한계 기록 (Ruling)

- **Ruling: 그룹 공유는 지문 행 복제 방식** — 쿼리 시점 매핑(대안)은 Stage 7~10 전면 수정 필요.
  행 복제는 증거가 각 버전에 남고 하위 경로 무변경. 잘못되면: 대표 판정 오류가 멤버에 전파 —
  EXACT_BYTES=SHA-256 전체 검증이 전제라 위험 최소.
- **Ruling: 오디오 없는 영상은 job FAILED + 영상 지문 유지** — 부분 증거를 완료로 처리하지 않고,
  재실행 시 재시도(오디오 없음은 영구 실패 → 재시도 비용 소량 발생, next4 §3 "완료 상태는 증거 저장
  성공 이후만" 준수).
- **한계**: 동시 실행은 순차(ResourceManager 게이트는 연결됐으나 병렬 worker 루프는 N4-09 자원
  설정과 함께) — 무제한 Task 금지 준수. per-disk 매핑 불명 → "shared" 보수적 공유.
- **한계**: Stage 4 예약은 fingerprints 캐시와 JobStore 이중 기록 — 캐시 무효화(파라미터 변경) 시
  job 재사용이 params_hash로 차단됨(키에 paramsHash 포함).

## 검증

- `N402Stage4Tests` 6/6: 대표 공유(Completed 1·Shared 9·지문 10버전), 재실행 Reused, 대표 재선정,
  취소→재실행, 오디오 없음 FAILED, 변경 파일 재계산.
- 전체 회귀: **388/388(Category!=Load)** — 기존 후보 정답 손실 0건(합성 범위).

## 변경 파일 (미커밋 — 승인 대기)

- src/Archive.Application/Stage4Scheduler.cs(신규), AnalysisPipeline.cs(Stage 4 연결),
  AudioFingerprinter.cs(HasCachedFingerprints), VisualFingerprinter.cs(동일),
  src/Archive.Storage/JobStore.cs(lease-by-key·ResetToQueued),
  tests/Unit/N402Stage4Tests.cs(신규 6건), docs/checkpoints/CP-059(신규), docs/STATUS.md

## 다음 카드

- **N4-03** — UniqueObserved 정밀 불일치 검증(다음 세션 권장 — 대형 카드).
