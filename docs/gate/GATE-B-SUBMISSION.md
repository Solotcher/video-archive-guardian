# GATE B 검수 요청 — 읽기 전용 MVP (2026-12-17 갱신)

> next4.md §11 GATE B 조건별 충족 상태. **독립 검수 요청 문서**이며, 파일 변경 기능의 실사용 승인을
> 의미하지 않는다. 검수자는 아래 "검증 방법"으로 직접 확인할 수 있다.
> 기준 HEAD: 3794592 (N4-00~04 완료, next4.md 4차 지시서)

## 조건별 충족 상태

| # | GATE B 조건(next4 §11) | 상태 | 검증 방법 |
|---|---|---|---|
| 1 | 실제 영상의 콘텐츠 분석이 끝까지 실행 가능 | **충족** — Stage 1~14 + P1-015 + Stage 4 스케줄러 종단(합성 코퍼스 + CLI smoke 실측) | `dotnet test --filter P1016CorpusTests`, CLI `analyze <폴더>` |
| 2 | 정확 중복·재인코딩·부분 중복 후보 출력 | **충족** — EXACT_BYTES, CROSS_VERIFIED, match_spans, coverage(CANDIDATE/VERIFIED). 시작 오프셋 클립 탐지 가능(Stage 8 오프셋 검색) | 코퍼스 recall 1.0 / precision 1.0(CP-053·056) |
| 3 | 영상·오디오 교차 비교 가능 | **충족** — Stage 8(CrossValidator) + 오프셋 검색 + **멀티트랙 트랙별 비교**(N4-04) | `--filter P1013CrossValidationTests`, `--filter N404MultiTrackTests` |
| 4 | 고유 및 Unknown 구간 구분 | **부분 충족** — DiscrepancyVerifier(N4-03): 1초 창 dense 관측으로 **앞/뒤 추가 구간의 UNIQUE_OBSERVED 실측 완료**. 중간 삽입은 Stage 8/9 설계 변경 필요 — BLOCKED(CP-061) | `--filter N403DiscrepancyTests` |
| 5 | 품질 평가 결과 및 근거 출력 | **충족** — P1-015 실측(VMAF·block/blur·오디오 레벨·멀티트랙) + 측정 파라미터 기록 | `--filter P1015QualityMeasureTests` |
| 6 | 중단 후 재개 검증 | **충족** — 취소 중단→재실행 최종 동일, 재시작 시 지문 캐시 재사용, Stage 4 스케줄러 취소→QUEUED 복원 | `--filter P1016bGateBTests`, `--filter N402Stage4Tests` |
| 7 | 실제 GUI에서 분석 결과 표시 | **v1 충족** — 분석 실행·요약 9지표·보존 권장·타임라인(VERIFIED/CANDIDATE/UNKNOWN)·언슬롭 UI(앱 시작 실측) | `dotnet run --project src/Archive.Desktop` |
| 8 | 실제 원본의 변경 경로 차단 | **충족** — P1-000 잠금, 파이프라인·Stage 4·13 읽기 전용, 코퍼스 실측 파일 무변경 | `--filter P1000ReadOnlyTests` |
| 9 | 전체 회귀 테스트 통과 | **충족** — 394/394(Category!=Load, skip 1·근거 명시) + RGA002 단독 4/4 | `dotnet test --filter "Category!=Load"` |
| 10 | 미검증 항목과 알려진 한계 문서화 | **충족** — 아래 미검증 목록 + STATUS known_risks + CP-057~061 Ruling + AUDIT-004 | docs/checkpoints/, docs/STATUS.md, docs/audit/AUDIT-004.md |

## N4(next4) 신규 기능 요약

| 기능 | 카드 | 커밋 |
|---|---|---|
| Stage 4 스케줄러 — 정확 중복 그룹 대표 지문 공유·JobStore 멱등 예약·ResourceManager 게이트 | N4-02 | 1452de7 |
| UniqueObserved 검증기 — 1초 창 dense 관측·방향별 소유 기록·Unknown 유지 | N4-03 | 1452de7 |
| fpcalc 멀티트랙 — 트랙별 지문 생성·Stage 8 트랙별 비교 | N4-04 | 3794592 |
| Stage 8 오프셋 검색 — 시작 오프셋 클립 탐지 | N4-03 | 87842d0(CP-056) |
| 스캔 비선형 해소 — 인덱스·단일 원자 트랜잭션 | N4-01 | 03c584d(CP-058) |
| TrackVerifier 안전 결함 해소 — Unknown 증거 Same 승격 차단 | N4-00 | 03c584d(CP-057) |
| UI 언슬롭 — 다크 테마·카드 레이아웃·한글 배지·타임라인 | P1-014 v1 | 4a9ce78·7a679a5 |

## 미검증 항목(외삽 금지 — next4 §10)

- **부하 실측**: 인벤토리 1만/5만 완료(스캔 75.6s/1508.4s — N4-01 개선 후 재측정 필요), 지문 100만+
  검색 미실측(10만까지만), 전 파이프라인 부하·다중 HDD 동시 읽기·24h/72h soak — **미실측**.
- **사용자 수동 상호작용 검증**(GUI 버튼 클릭으로 실제 분석 실행) — 자동 검증 불가, 사용자 확인 필요.
- **저해상도(160×90) 합성 VMAF 절대값은 모델 스케일 밖**(실측 52~55) — 실물 해상도 캘리브레이션 필요.
- **중간 삽입/광고 제거 탐지**: Stage 8 단일 오프셋 검색·Stage 9 CROSS_VERIFIED 전용 한계 — **BLOCKED**
  (piecewise 정렬 등 설계 변경 사용자 결정 필요 — CP-060·061). 앞/뒤 추가는 실측 완료.
- 장시간 안정성은 단기 테스트로 외삽하지 않는다(next4 §10).

## 알려진 한계 요약

- Stage 9 프레임 매칭 O(N·M) — 10만+ 프레임 스케일 보강 필요(AUDIT-003).
- 품질 측정 구간 10s 상한(샘플링), threshold 24·dense probe·완전 커버 상수는 합성 실측 기준 실험값.
- testsrc2류 자기유사성 소재는 역방향 오탈 커버 가능 — Stage 13 REVIEW로 방어(실측).
- Stage 4 스케줄러 순차 실행(per-disk 매핑 후속 N4-09), fpcalc 오프셋 검색 64청크(~2분) 상한.
- 스캔 잔여 비선형(파일당 고정 디스크 I/O — 1만→5만 24.3배, 병렬화는 N4-02 후속).

## 파일 변경 안전

- 분석 파이프라인 전 경로 읽기 전용(원본 변경 없음 — 코퍼스 실측 해시 대조 확인).
- 격리·이동·복구는 FileMutationGate 잠금 유지, UI에 명령 노출 없음.
- **GATE B 통과는 파일 변경 기능의 실사용 승인이 아니다** — GATE A 재검수가 선행된다.

## 사용자 수동 검증 체크리스트

```
1. dotnet run --project src\Archive.Desktop
2. 테스트용 합성 영상 폴더 경로 입력 → [폴더 추가]
3. 모드 "정밀" 선택 → [분석 시작]
4. 요약 9지표 확인(분석 파일 수·정확 중복·지문 후보·검증 승격·트랙 충돌·품질 실측·검증 구간)
5. 보존 권장 목록 확인(유지·격리 후보·검토 필요·보류 배지)
6. 타임라인 확인(초록=정밀 검증, 노랑=후보, 회색=미분석, 파랑=고유 확인)
7. 앱 종료 후 재실행 → 동일 결과 확인(재개)
8. 원본 파일이 변경되지 않았음 확인(크기·mtime 대조)
```
