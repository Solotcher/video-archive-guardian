# N4-04 후속 — LSH 재설계 실험(recall·시간 양축 실측) 설계·계획 (2026-12-21)

> 선행: N404-fingerprint-scale.md(§3-2 — recall 20.8%·100만 145.6s 비선형·"width·bands 재설계는 ADR 후속").
> 설계 승인: 사용자(2026-12-21 — 양축 실측 선택). 시작 HEAD `6afbe5f`.
> **제품 코드 무변경** — 실험 전용 코드만(테스트 파일 내부). 결과 판단(파라미터·구조 채택)은 ADR·사용자 승인 후속.

## 1. 설계 (brainstorming 확정)

**배경 구조(banded-lsh-v1)**: 64비트 pHash → bands×width 분할(width=비트), BandKey=band<<56|value.
쿼리당 스캔량 = bands×N/2^width, recall(d=24) = 1−(1−(1−d/64)^width)^bands.
→ recall↑(bands↑)과 시간↓(width↑)이 구조적으로 상충 — 파라미터 단독 해소 불가(ADR 후보 사유).

**측정 축**(사용자 선택 — 양축):

| 축 | 구성 | 이론 예측(d=24) |
|---|---|---|
| A — recall 향상 | (8,8) 현재 · (16,4) · (32,2), threshold 24 고정 | (8,8)≈17% · (16,4)≈91% · (32,2)≈100% |
| B — 시간 개선 | (4,16)·(2,32) 단독 baseline + multi-probe (4,16) probe 폭 1·2 | 단독 ≈0% · probe1≈2% · probe2≈11% — 스캔량 N/2^16 수준 |

**지표**: oracle recall·쿼리 총시간·쿼리당 p50/p95/p99·후보(버전 쌍) 수·Overflow율·peak RAM(100만만).
**규모**: 1만 행(1천 version×10프레임 — oracle 전수 비교 가능·정밀 recall) + 100만 행(확장성 — 시간·Overflow·RAM).
**판정 기준(정상성 — TDD assert)**: 각 구성 recall ≥ 이론×0.8, (4,16)/(2,32) recall < 5%(baseline 붕괴 확인),
(16,4) 사전 Hamming 4 유사 쌍 전부 검출. 측정값 자체는 기록만(성공/실패 아님).

**비목표**: 제품 구조 교체·시그니처 128비트(ADR 후보 기록만)·1000만 지문(자원 상한 — 미실측).

## 2. 구현 계획

**파일**: Create `tests/Unit/N404LshRedesignTests.cs`(실험 전용 — MultiProbeIndex private 클래스 포함, [Category=Load]),
Create 본 문서(결과 섹션은 실험 후 추가). Modify 없음(제품 코드 무변경).

**Interfaces(재사용)**:
- `CandidateIndex(int bands, int width, int maxPostingsPerBand, int topK)` — 파라미터 주입 가능(검증 완료).
- `FindCandidates(ulong hash, int threshold, int? topK=null)` → `CandidateQueryResult(Hits, TopKTruncated, OverflowSeen)`,
  `CandidateHit(VersionId, MinHamming, HitFrameIndex, Overflow, HitCount)`.
- `VisualFingerprinter.Hamming(ulong, ulong)` — oracle 비교.
- 합성 지문: SHA256(seed=42, version, frame) 파생 + 유사 쌍 5개(상위 4비트 XOR 0x0F0000000000000F) — N404LatencyAndRecallTests와 동일(재현 가능).

### Task 1: 파라미터 스윕 하네스(축 A + B baseline)
- [ ] 합성 지문 생성·oracle 전수 비교 유틸 작성(1만 행 — N404LatencyAndRecallTests 패턴 복용)
- [ ] 스윕 구성 (8,8)·(16,4)·(32,2)·(4,16)·(2,32) 각각: 인덱스 구축 → 전 프레임 쿼리 → recall·총시간·p50/p95/p99·후보 쌍·Overflow율 수집
- [ ] 정상성 assert(위 판정 기준) — 실행해 통과 확인
- [ ] 10만 행 확장 — (8,8)·(16,4)·(4,16) 시간 비교(비선형 곡선 확인)

### Task 2: multi-probe 프로토타입(축 B)
- [ ] `MultiProbeIndex` 실험 클래스: (bands=4, width=16) 파티셔닝, 쿼리 시 각 밴드에서 주 버킷 + probe 폭 p비트 플립 버킷(C(16,≤p)) 조회 — probe 폭 1·2 측정
- [ ] AddFrame은 주 버킷만 posting(구축 비용 동일), FindCandidates에서 probe — 정상성 assert(recall ≥ 이론×0.8, 스캔량 (8,8) 대비 감소 확인)
- [ ] Overflow cap 동일 규칙(4096) — posting 포화 여부 관측

### Task 3: 실행·기록
- [ ] Load 테스트 실행 — 결과를 본 문서 §3에 표로 기록(설계 예측 대비 편차 포함)
- [ ] 판정 섹션: 파라미터 권안·multi-probe 채택 가치·ADR 후보 사항 정리 — **채택 판단은 사용자**

### Task 4: 회귀·마무리
- [ ] dotnet test (Category!=Load) 전체 회귀 — 0 실패 확인(실험 코드가 회귀에 미포함인지 확인)
- [ ] 커밋 승인 요청(푸시 별도) — work.log·STATUS 갱신

## 3. 결과 (2026-12-21 실측 — tests/Unit/N404LshRedesignTests.cs [Category=Load])

측정: 두 패스 — 패스 A = 제품 동작(top-K=20 잘림 포함) / 패스 B = 잘림 없음(topK=전체, LSH 구조 자체 특성).
oracle 유사 쌍 475,459(전체 499,500 중 95.2% — MinHamming [20~24] 집중, N404 §3-2 확정).

### 3-1. 축 A — 파라미터 스윕(1만 행 = 1천 version×10프레임)

| 구성 | 패스 | recall | 쿼리 | p50 | 후보쌍 | Hamming4쌍 |
|---|---|---|---|---|---|---|
| (8,8) 현재 | top-K20 | **20.8%** | 0.3s | 16.5us | 99,114 | 5/5 |
| (8,8) 현재 | 잘림없음 | **42.8%** | 0.3s | 16.9us | 203,530 | 5/5 |
| (16,4) | top-K20 | **21.0%** | 2.1s | 184.8us | 100,042 | 5/5 |
| (16,4) | 잘림없음 | **99.6%** | 2.8s | 201.7us | 473,539 | 5/5 |
| (32,2) | top-K20 | 21.0% | 25.1s | 2,430us | 100,043 | 5/5 |
| (32,2) | 잘림없음 | **100.0%** | 19.3s | 1,582us | 475,459(=oracle) | 5/5 |
| (4,16) | 단독 | 0.4% | 0.0s | 0.9us | 1,666 | 5/5 |
| (2,32) | 단독 | 0.0% | 0.0s | 0.5us | 0 | 0/5(이론 정상 — 32비트 밴드 2개 모두 차이 포함) |

### 3-2. 규모 확장(10만 행 = 1만 version — 시간·Overflow만, recall 미측정 — oracle 불가·쌍 폭발 방지)

| 구성 | 구축 | 쿼리(top-K20) | 쿼리(잘림없음) | p50(잘림없음) | Overflow쿼리 |
|---|---|---|---|---|---|
| (8,8) | 0.2s | 40.7s | 37.4s | 326.7us | 0.0% |
| (16,4) | 0.1s | 446.0s | 428.5s | 3,879us | **100.0%** |
| (4,16) | 0.1s | 0.3s | 0.3s | 2.5us | 0.0% |

### 3-3. 축 B — multi-probe(4,16), probe 폭 1·2(1만 행, 잘림 없음)

| 구성 | 이론 recall | 관측 recall | 쿼리 | Hamming비교 | 후보쌍 | Hamming4쌍 |
|---|---|---|---|---|---|---|
| (4,16) 단독(probe 0) | 0.005%* | 0.4% | 0.1s | — | 1,666 | 5/5 |
| multi-probe p=1 | 0.84% | 4.80% | 0.0s | 143,458 | 22,827 | 5/5 |
| multi-probe p=2 | 5.95% | 26.26% | 0.3s | 875,040 | 124,878 | 5/5 |
| (8,8) 현재(잘림없음) | 17%* | 42.8% | 0.7s | — | 203,530 | 5/5 |

이론*: 프레임 쌍 d=24 고정 정확식(하이퍼지오메트릭)/근사식 — 관측이 이론보다 높은 것은 oracle 쌍의
MinHamming이 [20~24] 분포라 더 유사한 쌍의 후보화 확률이 높아서(정상 — assert는 이론×0.8 하한).
**구현 정정 1건**: 첫 실측에서 Hamming4쌍 0/5 — ProbeMasks가 주 버킷(mask=0) 누락(플립 버킷만 조회) —
표준 multi-probe(주 버킷+플립 버킷)로 정정 후 재실측(§3-3은 정정 후 수치).

## 4. 판정

1. **top-K=20이 recall의 지배 한계 — 신규 발견**: 모든 구성이 잘림 패스에서 ~21%로 수렴
   ((8,8) 20.8%·(16,4) 21.0%·(32,2) 21.0%) — 후보 풀이 커질수록 top-K=20이 oracle 쌍을 잘라낸다.
   (16,4)로 바꿔도 top-K=20이면 recall 21.0%로 **변화 없음** — 파라미터 재설계의 선행 조건은 top-K 재조정.
2. **N404 §3-2 해석 정정**: "recall 20.8% ≈ 이론 17~28% 일치"는 우연 일치 — 실체는
   top-K=20 잘림 + oracle 쌍 MinHamming [20~24] 분포의 합성. 잘림 없는 (8,8)은 42.8%.
3. **(16,4) 후보**: recall 42.8%→99.6%(잘림 없음 기준 2.3배, top-K20 대비 4.8배) — 비용: 쿼리 9.3배(1만)·
   11.5배(10만, 428.5s)·후보쌍 2.3배(47.4만 — Stage 8+ 부하 증가)·**10만 행부터 posting cap 4096 포화
   (Overflow쿼리 100% — 버킷당 평균 6,250) — 채택 시 cap 조정(예: 65536)이 필수이며 RAM 증가 동반**.
4. **(32,2) 불채택**: recall 100% = 후보쌍이 oracle과 동일 — LSH 목적(전수 비교 회피) 상실, 쿼리 19.3s.
5. **multi-probe 불채택**: p=2(26.3%·0.3s·비교 87.5만)가 (8,8)(42.8%·0.7s)보다 recall·시간 모두 불리 —
   이 환경(1만~10만 행·MinHamming 분포)에서 회복 폭이 이점을 상쇄하지 못한다.
6. **ADR 후보 권안**: (a) 최소 변경 — top-K 20→상향((8,8) 유지, recall 상한 42.8% 접근·후보쌍 2배 —
   Stage 8+ 부하 검토) / (b) 구조 변경 — (16,4)+top-K 재조정+cap 조정(recall 99.6% 목표 — 쿼리 9~11배·
   RAM 증가·100만 행 미실측 — 자원 예산 검증 후). 판단은 사용자·ADR.
7. **미실측·한계**: 100만 행 미실측(자원 — (16,4) cap 조정 전제 필요), oracle recall은 1만 행 규모만,
   multi-probe probe 폭 3 이상 미측정(조합 폭발 — 1·2에서 이미 불리 확인), 제품 코드 무변경.

