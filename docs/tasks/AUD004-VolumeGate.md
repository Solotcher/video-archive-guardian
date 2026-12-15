# TASK AUD-004: 동일/교차 볼륨 분리

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: AUD-003 (완료). PRD §20.2(next.md) AUD-004 — 검증: 드라이브 문자 아닌 **볼륨 ID** 판단, junction 우회 방어, 격리 디렉터리 스캔 제외
- 근거: PRD §14.2(파일 신원·보호), §14.3(동일/교차 상태 머신 분리), §13(격리 내역), INV-04·06

## 목표

볼륨 일련번호(FILE_ID_INFO) 기반으로 same-volume/교차 볼륨 경로를 분리하고, 격리 디렉터리 재유입·여유 공간 부족을 게이트로 차단한다.

## 허용 수정 범위

- `src/Archive.Application/PlanGate.cs`(게이트 4종 추가), `SafeExecutor.cs`, `CrossVolumeCopier.cs`, `tests/Unit/Aud004VolumeTests.cs`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 드라이브 문자 비교로 볼륨 판단 금지 (junction·mount 우회)
- 볼륨 판별 실패를 성공으로 통과 금지 (fail closed)
- 격리 디렉터리를 스캔 루트 내부에 허용 금지
- resolver 기본 구현은 NativeFileId(FILE_ID_INFO) 유지

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. 볼륨 판별 추상화: `Func<string, ulong?> volumeResolver` 주입(기본 NativeFileId.GetId — reparse 따라가 최종 볼륨 반환)
2. SafeExecutor: source·dest 볼륨 동일 검증(다르면 거부 — 교차는 CrossVolumeCopier 전용), 판별 실패 fail closed
3. CrossVolumeCopier: source·dest 볼륨 **다름** 검증(같으면 거부 — SafeExecutor 전용)
4. PlanGate.RequireDestOutsideScanRoots: quarantineRoot가 roots의 스캔 루트 하위면 거부(격리 재유입 방지)
5. PlanGate.RequireFreeSpace: dest 여유 공간 ≥ source 크기(부족 시 거부) — freeSpaceResolver 주입
6. junction 테스트: junction 하위 경로의 볼륨 serial == 대상 볼륨 serial 실측

## 검증 조건 (완료 판정, TDD)

RED(8/8 실패)→GREEN:
1. 교차 볼륨을 same-volume 경로로 전달 → 거부
2. 동일 볼륨을 cross-volume 복사로 전달 → 거부
3. 볼륨 판별 실패 → fail closed
4. 격이 루트가 스캔 루트 하위 → 거부
5. dest 여유 공간 부족 → 거부
6. junction 하위 볼륨 serial == 대상 볼륨 serial(우회 방어 근거)
7. 기본 resolver 정상 same-volume 실행 통과(회귀 없음)
8. CrossVolume 정상(다른 serial stub) 통과
