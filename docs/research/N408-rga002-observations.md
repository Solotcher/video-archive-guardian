# N4-08 — RGA-002 rename PoC 정밀 실측 보고 (2026-12-17)

> next4.md §3 N4-08(§125). 시작 HEAD `9cbf06a`. 자체 생성 scratch 파일만 사용(실제 원본 미접근).
> 테스트: `tests/Unit/N408Rga002RepeatTests.cs`·`N408RenameBufferTests.cs`(진단).

## 1. 실측 방법

- 기존 PoC 테스트의 5회 백오프 재시도를 제거하고 **1회 시도 × 20회 반복** 실측
  (next4 §125 "실패 원인을 재시도로 숨기지 않는다").
- 각 회차: 새 파일 생성 → 파일 ID 사전 조회 → DELETE 접근 핸들 획득 → SetFileInformationByHandle
  (FileRenameInfo) rename → 핸들 닫힘 후 파일·ID 상태 검증.
- 실패 단계·Win32 오류는 진단 전용 조회(`NativeFileId.GetIdForDiagnostics` — 동작 불변)로 확정.

## 2. 실측 결과 (단독 반복 20회, 여러 실행에서 재현)

| 관측 | 횟수(대표 실행) | 내용 |
|---|---|---|
| rename 자체 실패 | 2~3/20 | **Win32Error=123(ERROR_INVALID_NAME)** — 원본 잔존(안전 계약 유지) |
| rename "성공" 후 **실제 파일명 손상** | 10~13/20 | 이동된 실제 이름 뒤에 쓰레기 바이트(예: `rga002-00-renamed.mkv᥃翺`), 일부 `.mkv.mkv` 중복 |
| 완전 성공(이름·ID 검증 통과) | 4~7/20 | 파일 ID 보존 확인 |
| 250ms 지연 재조회 | — | null 유지 — **일시적 잠금이 아닌 이름 손상** |

# N4-08 — RGA-002 rename PoC 정밀 실측 보고 (2026-12-17)

> next4.md §3 N4-08(§125). 시작 HEAD `9cbf06a`. 자체 생성 scratch 파일만 사용(실제 원본 미접근).
> 테스트: `tests/Unit/N408Rga002RepeatTests.cs`·`N408RenameBufferTests.cs`(진단).

> **최종 판정(수정 완료)** — §5 참조. 근본 원인 FILE_RENAME_INFO.FileName NUL 종결 누락 →
> 수정 후 20회·100회·1,000회 실측 **결함 0건**(한글·영문·특수문자·긴 이름·대소문자 확장자 포함).

1. **"간헐 실패"는 확률 문제가 아니라 이름 손상 결함**: rename 후 실제 파일명 뒤에 쓰레기 바이트가
   포함되어 이동된다. 예상 이름으로의 존재 확인·ID 조회는 실패하고, 실제 파일은 쓰레기 이름으로 존재한다.
2. **기존 PoC의 백오프 5회는 이 결함을 숨겼다** — 재시도 중 정상 이름 케이스가 통과해
   "간헐 환경 문제(백신 가설)"로 기록되었다. 백신 간섭 가설은 이 실측으로 **대체됨**(확인 전 추정 폐기).
3. **운영 영향**: SafeExecutor 경로에서 rename 후 경로 기반 검증이 실패하면 fail closed로 중단되지만,
   source는 이미 이동된 상태라 **파일이 쓰레기 이름으로만 존재** — 파일 유실로 관측되는 상황.
   격리 실행 전 안전 게이트(FileMutationGate·계획 승인)가 유지되는 한 실제 원본에 대한 위험은
   제한적이나, **핸들 기반 rename PoC는 안전하지 않음**이 실측으로 확정.
4. **버퍼 구성 진단**: 동일 방식(FILE_RENAME_INFO Sequential, OffsetOf 기반)의 버퍼는
   FileNameLength·이름 영역이 정확(진단 테스트 통과) — 원인은 실행 경로의 다른 요소.
   후속: rename 직후 파일명 열거·버퍼 덤프 등 원인 특정 필요. **결함 원인 특정 전까지
   핸들 기반 rename의 운영 사용은 금지 유지**(경로 기반 이동 자동 우회도 금지 — next4 §125).

## 4. 근본 원인 확정과 수정(사용자 승인 지시 §2)

- **원인**: MSDN FILE_RENAME_INFO는 FileNameLength="bytes, null not required"로 기술하면서
  FileName을 "**NUL-terminated** wide-character string"으로 요구(문서 내 모순) —
  기존 코드는 NUL 종결 없이 이름만 기록 → 파일 시스템이 버퍼 뒤 힙 쓰레기를 이어 읽어
  실제 파일명 손상(쓰레기 2~4문자·".mkv" 잔재 — hex 관측으로 확정, 회차별 가변).
- **최소 재현 분리**(제품 코드 무변경 P/Invoke): NUL 없음 → 123·쓰레기 이름 재현(비결정),
  NUL 추가 → 정상 이름 — **제품 버퍼 구성 문제 확정(OS 문제 아님)**.
- **수정**: `RenameByHandle`에 NUL 종결 2바이트 추가(FileNameLength는 NUL 미포함 유지 —
  문서 "null not required" 호환), `ReplaceIfExists`에 `MarshalAs(UnmanagedType.Bool)` 명시.
- **수정 후 실측**: 20회·**100회**(한글·영문·특수문자·180자 긴 이름·대소문자 확장자)·
  **1,000회**(Load) — **결함 0건**(이름 정확·파일 신원 보존·SHA-256 불변·원본 부재·목적지 존재).
  테스트 하네스 정정 1건: 대소문자 확장자(.MKV)에서 `Replace(".mkv")` 불일치 → `Path.ChangeExtension`.

## 5. 판정 및 후속(수정 완료 후 갱신)

- RGA-002: **수정 완료·재검증 PASS** — 이름 손상 결함(NUL 종결 누락) 수정 후 1,020회 실측 결함 0건.
  푸시 승인 요청(사용자 지시 §1 "원격 main 푸시는 RGA-002 수정 및 재검증 후 승인받는다").
- 일반 회귀 중 경쟁 반복: 전체 회귀에서 본 테스트 실행 — 수정 후 실패 없음.
- RGA-006(강제 종료 경계 테스트): 전용 scratch·프로세스 kill 하네스 필요 — **BLOCKED**(별도 승인).
- RGA-007(실제 타 볼륨): 사용자 제공 scratch 2곳 필요 — **BLOCKED**(환경 미제공).
- 안전 불변조건: rename 실패 시 원본 잔존 확인(안전 계약 유지) — 우회 금지 원칙대로 fail closed.
