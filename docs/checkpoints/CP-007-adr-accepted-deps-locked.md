# 체크포인트 CP-007: ADR 수락 및 dependency 고정 완료

- 일시: 2026-12-15 (KST)
- 승인: 사용자가 Phase 0 결과 + ADR-0001~0005 **전부 승인**, 다음 단계 "dependency 고정 후 T010 Domain 착수" 선택

## 완료 증거

1. ADR-0001~0005 상태를 "제안" → **"수락 (2026-12-15 사용자 승인)"** 갱신
2. `third_party/DEPENDENCIES.md` 작성:
   - ffmpeg/ffprobe 9.0.1 (gyan.dev, WinGet) SHA-256 **고정** — GPL v3 구성, 번들 배포 시 LGPL 빌드 교체(ADR-0005)
   - fpcalc v1.6.2 **선정**(미설치 — Phase 1 확보, FFmpeg 기반 LGPL 빌드)
   - .NET 10 SDK **선정**(**미설치 — T010 착수 blocker**)
   - VDF/Czkawka 비교 도구 기준 버전 기록(번들 금지)
3. STATUS 갱신: 다음 작업 T010, blocker 명시

## 현재 상태

- **blocker: dotnet SDK 미설치** (런타임은 존재, SDK 없음). 설치는 시스템 변경이므로 별도 사용자 승인 하에 진행(PRd §20.3.4 신규 dependency 승인 원칙).
- src/ 미생성 — T010은 SDK 설치 직후 착수.

## 재개 위치

1. .NET 10 SDK 설치 (사용자 승인 후) → `dotnet --list-sdks` 확인
2. PRD T010 착수: sln + `src/Archive.Domain` (interval, identity, 불변조건 검증 타입) + xUnit 단위 테스트, no file mutation
3. 병행: fpcalc v1.6.2 (LGPL 빌드) 확보 후 `third_party/DEPENDENCIES.md`에 SHA-256 추가
- 재개 시 읽을 문서: `docs/PRD.md` → `docs/STATUS.md` → 본 체크포인트 → `docs/adr/` → `git log --oneline`
