# GATE B 검수 요청 — 읽기 전용 MVP (2026-12-16)

> next3.md §11 GATE B 조건별 충족 상태. **독립 검수 요청 문서**이며, 파일 변경 기능의 실사용 승인을
> 의미하지 않는다(next3 §11). 검수자는 아래 "검증 방법"으로 직접 확인할 수 있다.

## 조건별 충족 상태

| # | GATE B 조건(next3 §11) | 상태 | 검증 방법 |
|---|---|---|---|
| 1 | 실제 영상의 콘텐츠 분석이 끝까지 실행 가능 | **충족** — Stage 1~14 + P1-015 종단(합성 코퍼스 실측) | `dotnet test --filter P1016CorpusTests` (재현 가능 코퍼스), CLI `analyze <폴더>` |
| 2 | 정확 중복·재인코딩·부분 중복 후보 출력 | **충족** — EXACT_BYTES, CROSS_VERIFIED, match_spans, coverage(CANDIDATE/VERIFIED) | 코퍼스 실측 recall 1.0 / precision 1.0(CP-053) |
| 3 | 영상·오디오 교차 비교 가능 | **충족** — Stage 8(CrossValidator), 상충 CROSS_CONFLICT 분리 | `--filter P1013CrossValidationTests` |
| 4 | 고유 및 Unknown 구간 구분 | **부분 충족** — CoverageVerifier 4종 분리(AUD-006), Unknown 누수 방지(INV-01). 단, UniqueObserved는 구조상 존재만 하고 실제 불일치 검증(고유 판정)은 아직 미수행 — 현재 Unknown만 생성된다(N4-03 범위) | `--filter CoverageVerifierTests` |
| 5 | 품질 평가 결과 및 근거 출력 | **충족** — P1-015 실측(VMAF·block/blur·오디오 레벨) + 측정 파라미터 기록 | `--filter P1015QualityMeasureTests` |
| 6 | 중단 후 재개 검증 | **충족** — 취소 중단→재실행 최종 동일, 재시작 시 지문 캐시 재사용 | `--filter P1016bGateBTests` |
| 7 | 실제 GUI에서 분석 결과 표시 | **v1 충족** — 분석 실행·요약 9지표·보존 권장 목록(앱 시작 실측) | `dotnet run --project src/Archive.Desktop` |
| 8 | 실제 원본의 변경 경로 차단 | **충족** — P1-000 잠금, 파이프라인·Stage 13 읽기 전용, 코퍼스 실측 파일 무변경 | `--filter P1000ReadOnlyTests`, CP-053 파일 무변경 |
| 9 | 전체 회귀 테스트 통과 | **충족** — 374+4(RGA002 단독) 통과(2026-12-17 재확인; Category!=Load — 부하는 별도 실측) | `dotnet test --filter "Category!=Load"` |
| 10 | 미검증 항목과 알려진 한계 문서화 | **충족** — 아래 미검증 목록 + STATUS known_risks + CP-049~053 Ruling | docs/checkpoints/, docs/STATUS.md |

## 미검증 항목(외삽 금지 — next3 §10)

- **부하 실측**: 1만/5만 파일 인벤토리(진행 중 — P1016cLoadTests), 100만~1000만 지문 검색은 단위
  실측만 존재(10만, P1012bScaleTests). 전 파이프라인 부하·다중 HDD 동시 읽기·24h/72h soak — **미실측**.
- **사용자 수동 상호작용 검증**(GUI 버튼 클릭으로 실제 분석 실행) — 자동 검증 불가, 사용자 확인 필요.
- **저해상도(160×90) 합성 VMAF 절대값은 모델 스케일 밖**(실측 52~55) — 실물 해상도 캘리브레이션 필요.
- ~~시작 오프셋 클립은 Stage 8 오프셋 무시 청크 비교 한계로 미탐지~~ — **해소**(CP-056: CompareAudioWithOffset 양방향 오프셋 검색, 코퍼스 StartOffsetClip 종단 실측 recall 1.0·경계 오차 1.4s). 검색 범위 64청크(~2분) 상한은 유지.
- **TrackVerifier 오디오 증거 승격 안전 결함 — 해소**(AUDIT-004/N4-00: Unknown·OnlyIn 증거가 섞여도 Same으로 승격되던 결함, fail closed 수정 — RED 3건 재현 후 GREEN).
- 장시간 안정성은 단기 테스트로 외삽하지 않는다(next3 §10).

## 알려진 한계 요약

- Stage 4 미연결 — 지문 생성이 전체 대상 실행(분류·작업 예약 없음).
- Stage 9 프레임 매칭 O(N·M) — 10만+ 프레임 스케일 보강 필요(AUDIT-003).
- 품질 측정 구간 10s 상한(샘플링), threshold 24·dense probe·완전 커버 상수는 합성 실측 기준 실험값.
- testsrc2류 자기유사성 소재는 역방향 오탈 커버 가능 — Stage 13 REVIEW로 방어(실측).

## 파일 변경 안전

- 분석 파이프라인 전 경로 읽기 전용(원본 변경 없음 — 코퍼스 실측 해시 대조 확인).
- 격리·이동·복구는 FileMutationGate 잠금 유지, UI에 명령 노출 없음.
- **GATE B 통과는 파일 변경 기능의 실사용 승인이 아니다**(next3 §11) — GATE A 재검수가 선행된다.
