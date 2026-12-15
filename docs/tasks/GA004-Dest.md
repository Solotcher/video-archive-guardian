# TASK GA-004: 목적지 경로 및 볼륨 검증 보강

- 상태: 완료 (2026-12-16, TDD RED→GREEN)
- 선행: GA-003 (완료). PRD §20.2(next2.md) GA-004
- 근거: PRD §14.2(처리 직전 신원 재확인), AUD-004 연계

## 구현 요약

1. **실제 경로 해석** (`NativeFileId.GetRealPath` / `ExactHasher.GetRealPath` 공개 래퍼):
   GetFinalPathNameByHandleW로 junction·symlink·mount를 해석한 실제 경로 반환.
   핸들 획득 실패·dangling reparse·과대 경로는 null — 호출자가 보수적으로 거부.
2. **DestinationGate 실경로 기반 판정**:
   - `ResolveDestRealPath`: 검증 시점에 목적지가 미생성일 수 있으므로 존재하는 가장 깊은 조상의
     실경로에 잔여 세그먼트를 결합. 존재하는 구성요소가 reparse인데 해석 실패 → 보수적 거부(fail closed)
   - `RequireDestOutsideScanRoots`: 목적지·스캔 루트 **모두 실경로**로 비교
     (외부처럼 보이지만 실제 스캔 루트 내부를 가리키는 junction 목적지 거부)
   - `RequireFreeSpace`: 실제 볼륨 루트 기준 DriveInfo(junction이 다른 볼륨을 가리켜도 올바른 볼륨)
3. **검증 이후 경로 교체 경쟁 방어**: SafeExecutor는 rename 직전, CrossVolumeCopier는 복사 직전
   목적지 스캔 루트 재검증(GA-002 keeper 잠금 패턴과 동일한 이중 검증).
4. **Scanner 격이 제외 정책**(전체 드라이브 스캔 시나리오):
   - `*.partial` 파일 분석 제외(불완전 콘텐츠)
   - 과거 계획의 `plans.destination_root` 하위 분석 제외(격이 파일 재유입 방지)
5. 교차 볼륨 원본 유지 정책 변경 없음(AUD-004 유지).

## 검증 (TDD)

RED 4/5 실측(실경로 헬퍼 제외) → GREEN:
1. junction으로 스캔 루트 내부를 가리키는 목적지 거부(승인도 junction 경로로 수행 — GA-003 목적지 바인딩)
2. 해석 불가(dangling) reparse 목적지 보수적 거부(볼륨 게이트 또는 목적지 게이트)
3. 스캐너는 *.partial 분석 안 함
4. 스캐너는 등록된 격이 목적지 하위 분석 안 함(전체 드라이브 시나리오, 목적지 밖 파일은 정상 분석)
5. 실제 경로 해석 동작 실측(junction→실제 스캔 루트, 일반 경로→자기 자신)

테스트 221/221(전체 회귀 + 불안정 제거 확인).
참고: 여유 공간 "다른 볼륨 junction" 시나리오는 단일 볼륨 테스트 환경 한계로 resolver 주입 테스트(AUD-004)와
실경로 코드 경로로 커버 — 실측은 단일 볼륨 범위.
