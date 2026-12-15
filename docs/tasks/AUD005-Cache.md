# TASK AUD-005: 파일 버전 및 캐시 무결성

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD + sequential-thinking 설계 확정**)
- 선행: AUD-004 (완료). PRD §20.2(next.md) AUD-005 — 검증: 현재 버전 전용 분석, 캐시 무결성, edge 무효화
- 근거: PRD §12.2 증분 판정 기반, INV-05(버전 변경 시 증거 무효), M04·M09

## 목표

exact 후보 분석이 **검증된 현재 버전만** 대상으로 하도록 수정하고, 파일이 과거 내용으로 돌아간 경우 current_version을 올바르게 전환하며, 오래된 후보 edge를 무효화한다.

## 허용 수정 범위

- `src/Archive.Application/ExactCandidateFinder.cs`, `src/Archive.Application/Scanner.cs`, `tests/Unit/Aud005CacheTests.cs`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- 과거 버전에 현재 파일의 해시 기록 금지
- 테스트 기준 하향 금지 (기존 테스트 통과 유지)
- 실제 사용자 파일 접근 금지

## 핵심 동작 명세 (sequential-thinking 설계 확정)

1. `SizeGroups`: file_versions를 files.current_version과 조인해 **현재 버전만** 후보 대상으로
2. `Scanner.UpsertVersion`: 파일이 과거 (size, mtime)로 돌아간 경우 — current_version의 값과 대조해 다르면 동일 (size,mtime) 기존 버전을 current_version으로 **전환**(VersionOutcome.Switched — 신규 생성 아님)
3. `ExactCandidateFinder`: FindCandidates 시작 시 current_version이 아닌 버전을 참조하는 candidate_edges를 state='STALE'로 무효화

## 검증 조건 (완료 판정, TDD)

RED(5/5 실패)→GREEN:
1. 과거 버전은 exact 후보에서 제외 (edge 없음), 현재 버전-B edge 존재
2. 과거 버전에 현재 해시가 기록되지 않음 (sha256 null), 현재 버전만 기록
3. 파일이 과거 내용으로 돌아가면 current_version 전환 (Scanner)
4. 오래된 edge는 STALE 무효화
5. 경로 기반 임시 ID('pathhash-')와 강한 신원('vol') 접두 구분
