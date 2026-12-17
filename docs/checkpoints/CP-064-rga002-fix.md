# CP-064 — RGA-002 결함 수정·재검증 PASS (2026-12-17)

> next4.md §3 N4-08 + 사용자 승인 지시 §2. 시작 HEAD `50d2428`(커밋 3건 승인 후). **푸시 승인 대기.**

## 근본 원인 확정 (systematic-debugging — Phase 1~3 완료)

- **결함**: rename "성공"(SetFileInformationByHandle true) 후 실제 파일명 뒤 쓰레기 바이트
  (예: `rga002-00-renamed.mkv᥃翺`) — 예상 이름 존재·ID 조회 실패. 간헐 Win32Error=123 동반.
- **증거 체인**: hex 관측(쓰레기 2~4문자·".mkv" 잔재·회차별 가변 — 버퍼 뒤 힙 데이터) →
  250ms 지연 재조회도 null(일시적 잠금 아님) → 핸들 닫힘 후 재검증(관측 방법론 배제) →
  **MSDN FILE_RENAME_INFO**: FileNameLength="bytes, null not required"이면서
  FileName="**NUL-terminated** wide-character string"(문서 내 모순 — 후자가 실제 동작) →
  **최소 재현**(제품 코드 무변경 P/Invoke): NUL 없음 → 123·쓰레기 재현(비결정),
  NUL 추가 → 정상 이름 — **제품 버퍼 구성 문제 확정(OS 문제 아님)**.
- **백신 간섭 가설 폐기**: 기존 PoC의 5회 백오프가 결함을 은폐한 것(재시도 중 정상 케이스 통과).

## 수정 (Phase 4 — TDD)

- `NativeFileId.RenameByHandle`: 이름 뒤 **NUL 종결 2바이트 추가**(FileNameLength는 NUL 미포함
  바이트 수 유지 — 문서 "null not required" 호환), `ReplaceIfExists`에
  `MarshalAs(UnmanagedType.Bool)` 명시(Windows BOOLEAN/DWORD union 4바이트).
- `NativeFileId.GetIdForDiagnostics` 추가(진단 전용 — GetId 동작 불변·fail closed 유지).

## 재검증 (사용자 지시 §2 요구 충족)

| 항목 | 결과 |
|---|---|
| 20회 반복(1차 실측 형식) | **결함 0건** — 이전 실측 10~13/20 손상 |
| **100회**(한글·영문·특수문자·180자 긴 이름·대소문자 .MKV) | **결함 0건** |
| **1,000회**(Load) | **결함 0건(2s)** |
| 파일명 정확성 | 의도 이름 그대로(쓰레기 바이트 0) |
| 파일 신원 | fsIdBefore == after(객체 보존) 전 회차 |
| SHA-256 | before == after 전 회차(내용 무손상) |
| 원본/목적지 | source 부재·target 존재 전 회차 |
| 재시도·백신 비활성화·조건 완화 | 미사용 — 은폐 금지 원칙 유지 |
| 전체 회귀(Category!=Load) | **406/407 통과(exit 0) — 실패 0건, skip 1(근거 명시 유지)** |
| RGA-002 단독 | **7/7 통과** |

- 테스트 하네스 정정 1건: 대소문자 확장자(.MKV)에서 `Replace(".mkv")` 불일치 → `Path.ChangeExtension`
  (테스트 데이터 버그 — 제품 결함 아님).

## 다음 세션 재개 위치

1. **푸시 승인** — 사용자 지시 §1에 따라 RGA-002 수정·재검증 완료. 커밋 4건(N4-07·04·08·수정분).
2. **§3 FFmpeg/libvmaf 대조 실험** — 별도 경로·대조군(동일/열화/서로 다른 영상)·모델·빌드 버전
   분리 검증. 교체는 라이선스·SBOM·회귀 검증 후.
3. **§4 지문 검색 보강** — p50/p95/p99·증분 갱신·brute-force recall 비교·LSH 재설계 실험.
4. **§5 RGA-006**(전용 scratch 합성 파일 장애 주입) — 승인됨. **RGA-007** — 타 볼륨 경로 사용자 지정 대기.
5. **N4-03 중간 삽입** — Stage 8/9 설계 변경 사용자 결정 대기(CP-060 옵션 (a)).
6. **N4-05/06** — PDQ 실험·비교 재생. **N4-09 장시간 Soak** — 핵심 결함 수정 완료(RGA-002) — 실행 승인 대기.

## 세션 상태

- HEAD = 50d2428(로컬 커밋 3건: N4-07·04·08). 미커밋: RGA-002 수정분(NativeFileId·N408 테스트·
  N408 보고서 갱신·CP-064·STATUS).
- 테스트: 전체 406/407(0 실패·1 skip 근거 명시), RGA002 단독 7/7, N404 Load 4케이스, N407 8/8.
