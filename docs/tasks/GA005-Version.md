# TASK GA-005: 파일 버전 및 해시 캐시 재검증

- 상태: 완료 (2026-12-16, TDD RED→GREEN)
- 선행: GA-004 (완료). PRD §20.2(next2.md) GA-005
- 근거: PRD §12.2(스캔·버전), §7.3(후보 분석), AUD-005 연계

## 구현 요약

1. **size+mtime만으로 내용 동일 확정 금지** (`Scanner.UpsertVersion`):
   - Unchanged 경로: 현재 버전에 해시 캐시가 있으면 **현재 파일 sha256을 재계산해 대조** —
     불일치(동일 size/mtime 보존 상태의 내용 변경) 시 새 버전으로 기록해 캐시 오염 방지.
     캐시가 없는 일반 파일은 기존 (size,mtime) 증분 유지(스캔 성능 — 분석 대상만 재검증 비용).
   - Switched 경로: 과거 버전 전환은 **강한 증거**(과거 버전 sha256 캐시와 현재 파일 sha256 일치)가
     있을 때만 허용. 캐시 없음/불일치는 보수적으로 새 버전.
2. **공유 쓰기 허용 해시 폐지** (`ExactHasher`):
   - ComputeFull·ComputePartial 모두 `OpenLockedRead`(FileShare.Read|Delete — 쓰기 차단)로만 읽는다.
     다른 프로세스가 쓰기 핸들 보유 중이면 열기 실패 — fail closed(불완전 읽기를 증명으로 사용 금지).
   - ComputePartial에도 읽기 전후 (size,mtime) 대조 추가(ComputeFull과 동일).
   - OpenReadShared 제거.
3. **해시 저장 조건부 트랜잭션** (`ExactCandidateFinder`):
   - `TrySaveFullHash(versionId, hex)`: version이 여전히 해당 파일의 current_version일 때만 저장
     (조건부 UPDATE). 계산 직후 current_version이 바뀌면 결과 폐기(저장 거부).
   - 분석 직전 `IsStillCurrent(versionId)` 검증 — 과거 버전이 되었으면 분석 자체를 진행하지 않음.
   - 전체 해시 저장 거부 시 해당 버전을 비교 집합에서 제외(결과 확정 금지).
4. **오래된 분석 결과·재활성화 정책**: edge 무효화(MarkStaleEdges, AUD-005 기존) +
   실행 단계 이중 방어(GA-003 VerifyExpectedState 현재 sha 대조, GA-002 핸들 신원 대조)로 커버.

## 검증 (TDD)

RED 3/5 행동 재현 + 2 컴파일 RED → GREEN:
1. 동일 size/mtime·다른 내용 → 과거 버전 전환 금지, 새 버전 기록, 과거 버전 sha 캐시 무오염
2. 되돌아간 파일은 sha 증거가 있으면 Switched(AUD-005 회귀 유지 — 쌍둥이+캐시로 증거 제공)
3. 캐시 증거 없는 되돌림은 보수적 새 버전(전환 금지)
4. 공유 쓰기 중인 파일의 전체 해시 계산 거부(writer 핸들 보유 → IOException), 핸들 해제 후 정상
5. 현재 버전이 아니면 해시 저장 거부(TrySaveFullHash false), 현재 버전은 저장

테스트 226/226(전체 회귀). AUD005 되돌아간 파일 테스트는 새 정책에 맞게 증거 제공 방식으로 갱신.

## 잔여 (문서화)

- 경로 교체·파일 신원 변경의 **동시** 재현은 별도 프로세스/fault-injection이 필요 — 확장 과제.
  실행 단계의 이중 방어(GA-002 열린 핸들 신원 대조, GA-003 expected_state 대조)가 최종 방어선.
- 해시 캐시가 있는 파일은 매 스캔마다 sha 재계산(정확성 우선) — 대용량 아카이브의 스캔 비용 증가 트레이드오프.
