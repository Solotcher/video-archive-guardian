# TASK T010: Domain — interval·identity·불변조건 타입

- 상태: 진행 중 (2026-12-15 착수)
- 선행: Phase 0 완료 + 사용자 승인(ADR 수락) + .NET 10 SDK 설치
- 근거: PRD §20.2 T010 ("Domain, interval, identity, policies | unit fixtures, no file mutation"), §15 M01, §8.2, ADR-0002

## 목표

불변조건(INV-01~07)을 타입 수준에서 강제하는 Domain 계층의 최소 골격을 구현한다.

## 허용 수정 범위

- `VAG.sln`, `src/Archive.Domain/`, `tests/Unit/` (Domain 테스트만)
- `docs/tasks/T010-Domain.md`, `docs/STATUS.md`, `docs/checkpoints/`, `logs/work.log`

## 금지 항목

- 실제 파일시스템 접근·파일 변형 (Domain은 순수 로직만 — PRD M01 "no file mutation")
- Application/Storage 등 다른 프로젝트 생성 (후속 TASK)
- 시간 표현: **모든 구간 경계는 정수 microseconds(64-bit)**, UTC 메타데이터와 PTS 분리 (PRD §12.1)

## 핵심 타입 명세 (최소 버전)

| 타입 | 요구 | 검증 |
|---|---|---|
| (시간 표현) | 래퍼 타입 없이 **long microseconds + `*Us` 접미 규약**으로 통일 (YAGNI — 래퍼 타입 불허 근거: 표현 단순성, PRD는 정수 us만 요구) | 규약 준수는 코드 리뷰로 확인 |
| `Interval` | 반열림 [start, end) — start ≤ end 강제, Length, 겹침/포함/합집합(연결 시만) | empty·인접·겹침·역전 케이스 |
| `IntervalSet` | 정렬·병합된 구간 집합 — union, difference, coverage 비율 계산, **Unknown 구간 표현**(INV-01: 미분석은 0초 아님) | 병합·차집합·coverage 단위 테스트 |
| `FileVersionId` / `FileIdentity` | version_id, size, mtime, volume, sample_hash 필드 — INV-05(변경 시 승인 무효)의 데이터 기반 | 동등성·불변성 테스트 |
| `VerifiedStatus` enum | Verified / UniqueObserved / Unknown (§8.2 3분할) | Unknown 누수 방지 테스트 |
| `ReasonCode` enum | PRD §15 최소 18종 | 존재·매핑 테스트 |

## 검증 조건 (완료 판정)

1. `dotnet build` 경고 없음, `dotnet test` 전부 통과 (실행 결과 기록)
2. INV-01 대응 테스트: IntervalSet이 Unknown을 별도 상태로 유지하는지
3. 커밋: build+test 통과 확인 후

## 비고

- 속성 표기([확인]/[설계])는 PRD 문서 규칙이며 코드에는 ReasonCode 등 PRD 열거값만 반영.
- xUnit 패키지 버전은 설치 후 최신 안정으로 고정하고 `third_party/DEPENDENCIES.md`에 추가 기록.
