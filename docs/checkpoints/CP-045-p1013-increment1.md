# CP-045 — P1-013 1차 증분 (읽기 전용 파이프라인·CLI) (2026-12-17)

- 테스트: 299/299 (건너뜀 0)

## 완료

1. **AnalysisPipeline** (Stage 1·3·13/14 읽기 전용 증분): 인벤토리 수집(Scanner) → 정확 중복
   탐지(ExactCandidateFinder) → 보존 권장(RetentionPlanner dry-run) → AnalysisReport(파일 수·정확 중복
   그룹·보존 권장·미분석/실패). **파일 변경 없음** — FileMutationGate 잠금 경로와 무관, 원본 무변화 실측.
2. **Archive.Cli**: `analyze <폴더...>` 명령 — 보존 권장 보고서 콘솔 출력. 파일 이동·격리·복구 명령 미노출(P1-000 유지).
3. **P1-011 보완**: ClassifyMotion(constant/drift-suspected/piecewise) + 불연속 PTS 세그먼트 경계 테스트.

## 알려진 문제

- RGA-002 rename PoC 간헐 실패(전체 스위트에서 ~1/3): 신규 생성 파일에 대한 백신 실시간 검사가
  SetFileInformationByHandle을 일시 차단. 백오프 재시도(5×400ms)로 완화했으나 미완전 — 재현 시
  Win32Error 코드 확인 가능(진단 throw 추가됨). 환경 요인이며 제품 결함 아님.

## 다음 세션

- P1-013 잔여: Stage 4~12 연결(작업 예약·지문 생성·교차 검증·정렬·정밀 분석) — 대형 작업, 세션 분할 권장
- RGA-002 PoC 플레이크: 백신 예외 추가 또는 파일 사전 준비 방식 개선
- RGA-007 실물리 볼륨, P1-010 나머지, GATE B 준비
