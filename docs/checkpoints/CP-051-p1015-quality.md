# CP-051 — P1-015 실제 품질 평가 완료 (2026-12-16)

## 완료 내용 (TDD — RED 실측 후 구현)

- **P1-015(실제 품질 평가)** — 커밋 e9fb026: `QualityMeasurer` + `MediaWorker.RunSegmentFilter·RunVmaf`
  + `SpanSegments` 공용 추출. Stage 12 쌍 중 **VERIFIED 커버리지 존재 쌍만**(참조 관계 적절성 —
  PRD §8) 측정한다:
  - 측정 구간: VERIFIED 최장 구간(상한 10s — 쌍당 비용 상한)의 세그먼트 대응 구간(오프셋 보정) —
    "동일 시간축 구간을 대상으로 비교"(next3 §8).
  - 영상 실측: **libvmaf**(양쪽 동일 해상도·30fps 통일 후 참조 비교), **blockdetect·blurdetect**
    (파일별 무참조 — 블록 노이즈·블러).
  - 오디오 실측: **volumedetect**(max/mean volume — 클리핑·무음·레벨 근거). 채널 손실은 Stage 12
    트랙 비교가 담당.
  - 근거 기록: values_json params에 측정 구간·오프셋·fps·스케일·ffmpeg 버전 기록(PRD §8 "품질 평가
    범위, 측정 알고리즘 및 신뢰도 기록").
  - 참조 관계 소멸(VERIFIED 제거) 시 기존 p1015 근거 **무효화**, 도구 부재 시 측정 생략·기존 Stage 12
    근거 유지(fail closed).
  - 파이프라인·CLI 노출(MeasuredPairs — "품질 실측 쌍").
- **SpanSegments 공용 추출** — Stage 11 세그먼트 교집합 조회와 P1-015가 동일 근거를 사용(4번째 중복 방지).

## 판정·한계 기록 (Ruling)

- **Ruling: 저해상도(160×90) 합성의 VMAF 절대값은 모델 스케일 밖**(실측: 동일 콘텐츠 재인코딩 52~55,
  CRF18>CRF23 반영 확인) — 테스트 임계를 실측 캘리브레이션(≥40)으로 정정. 절대 임계는 실물 해상도
  코퍼스(P1-016)에서 캘리브레이션. 잘못되면: 저해상도 실물 파일을 과소 평가.
- **Ruling: 참조 관계 소멸 시 측정 근거 무효화** — VERIFIED가 제거된 쌍의 기존 측정치는 무효 근거
  (측정 전제가 깨짐)로 DELETE. 잘못되면: 대응 검증 없는 쌍에 VMAF 근거가 남아 판단 오염.
- **Ruling: 0폭 구간 조회 오용 정정** — 세그먼트 조회는 런 전체 범위로(0폭은 항상 빈 결과 — 실측
  진단으로 발견).
- **shortcut: 측정 구간 10s 상한·샘플링** — 전 구간 측정은 비용 선형 증가 — P1-016 부하 실측에서
  재조정. 클리핑·무음 판정은 근거 표시이며 Stage 13은 여전히 품질 근거를 자동 판정에 미사용(GA-007).

## 다음 세션 재개 위치

1. **P1-014(실제 GUI)** — Avalonia 기존 구조 유지, 대시보드·분석 화면·중복 그룹·타임라인·보존 권장
   화면(next3 §9). "UI ViewModel 테스트만으로 완료 처리 금지" — 실제 실행·상호작용 검증 필요.
2. **P1-016(통합·부하 테스트)** — 합성 코퍼스 manifest 기반 precision/recall·경계 오차 실측, 1만/5만
   파일 부하(next3 §10).
3. **GATE B 검수 요청** — 잔여: GUI 표시(P1-014), 중단 후 재개 검증, 부하 실측(P1-016).

## 세션 상태

- HEAD = e9fb026 = origin/main (푸시 실측). 테스트 **348/348(RGA002 제외)+RGA002 단독 4/4**.
- 신규: QualityMeasurer, SpanSegments, P1015QualityMeasureTests(6건). MediaWorker 측정 실행기 2종.
- P1-013(Stage 1~14) + P1-015 완료 — 남은 지시서 작업: P1-014 GUI, P1-016 통합·부하, GATE B.
