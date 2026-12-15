# CP-041 — next3.md §13 세션 완료 (P1-000·RGA-001/002·P1-010~012)

- 테스트: 275/275 (건너뜀 0, 병렬화 비활성화, 2회 연속)
- 범위: next3.md §13 — P1-013 진입 전까지

## 완료

1. **P1-000 읽기 전용 잠금**: FileMutationGate(기본 잠금) — SafeExecutor.ExecuteQuarantine /
   CrossVolumeCopier.CopyToVolume / Recovery.Restore 진입 차단. 해제 수단은 internal SetUnlocked +
   InternalsVisibleTo("Unit") 전용(Desktop/CLI·설정 파일로 해제 불가 — 리플렉션으로 public 표면 실측).
   테스트는 Unit 어셈블리 [ModuleInitializer]로 해제(테스트 전용 경로). 분석 중 원본 크기·해시·mtime 무변화 실측.
2. **RGA-001**: keeper 핸들 foreach using 결함 수정 — keeperHandles lease(저널 확정까지 유지, finally 전체 해제).
   검증 경계 훅(OnKeeperVerifiedForTest)으로 결함 코드에서 RED 관측(rename 성공) → 수정 후 차단 확인.
3. **RGA-002**: NativeFileId.GetIdFromHandle(열린 핸들 FILE_ID_INFO — 경로 재오픈과 구분, 실패=null→fail closed),
   경로-핸들 객체 일치 확인(오픈 후 경로 교체를 이동 전 거부), 핸들 rename PoC(SetFileInformationByHandle —
   파일 객체 보존 실측), OnSourceOpenedForTest 훅.
4. **P1-010**: Scanner 재작성 — 자체 재귀 순회(recursive 적용), 컨테이너 시그니처 미디어 검증
   (MKV/EBML·ftyp·FLV·AVI·TS — 확장자 오류 영상 수집, 비영상 제외), 파일 단위 오류 지속(잠금 파일도 스캔 완료),
   취소 시 generation 미확정(missing 확정 금지), 접근 불가 디렉터리 구분(열거 실패 시 온라인 유지 — INV-01).
5. **P1-011**: TemporalAligner 양자화 오프셋 히스토그램 — O(N)+O(K·N), K≤64 상한(복잡도 문서화).
   60k 히트(20k 고유 오프셋) 8.9초→수백 ms. B 역행 제외, 최대 간격(60s) 분리, 무관 우연 일치 outlier.
6. **P1-012**: CandidateIndex posting 상한 실제 적용(도달 후 추가 중단 — 160→112 실측), Overflow 미정보 표시 유지,
   RemoveVersion(파일 단위 삭제), HitCount(연속성 재료), TopKTruncated 명시, AlgorithmVersion·파라미터 노출.

## 기타

- 테스트 병렬화 비활성화([assembly: CollectionBehavior]) — 전역 잠금 토글·파일시스템 테스트 상호 간섭 제거
- AUDIT-003 등록, STATUS 전면 갱신, AUDIT-002는 유지

## 다음 세션

- 독립 검수 응답 후: P1-013(통합 분석 파이프라인 — 사용자 검토 승인 필요) → P1-014~016 → GATE B
- RGA-003~008 지속 추적
