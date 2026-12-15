# TASK T080: offline release / SBOM / user docs

- 상태: 진행 중 (2026-12-15 착수, 사용자 승인, **TDD(SBOM drift 검증) + sequential-thinking 설계 확정**)
- 선행: T070 (완료). PRD §20.2 T080 — 검증: **clean VM, no network, recovery docs**
- 근거: PRD §19.1 릴리스 gate(SBOM·고지문·manifest·오프라인 패키지), §20.3.4(신규 dependency 별도 승인 — SBOM 도구 설치 없이 수작성), ADR-0005(번들 라이선스 전략)

## 목표

CycloneDX SBOM, 오프라인 publish 스크립트, 복구·사용자 문서를 작성한다. **clean VM은 미실측**으로 명시한다.

## 허용 수정 범위

- `sbom/cyclonedx.json`(신설), `tests/Unit/SbomTests.cs`, `scripts/publish-offline.ps1`, `docs/recovery.md`, `docs/user-guide.md`, 본 지시서, STATUS/체크포인트/로그

## 금지 항목

- SBOM 도구(dotnet CycloneDX 등) 설치 금지 — 신규 dependency는 별도 승인 필요(PRD §20.3.4), 수작성 CycloneDX 1.5 사용
- ffmpeg GPL 빌드를 번들 패키지에 포함 금지 (ADR-0005 — 배포용은 LGPL 빌드 교체 과제)
- clean VM 실측을 실측처럼 기록 금지 — 미실측 명시
- publish 출력물 커밋 금지 (dist/ gitignore)

## 핵심 동작 명세

1. SBOM: CycloneDX 1.5 JSON — 본체 + NuGet 구성요소(Avalonia 12.2.1×3, Microsoft.Data.Sqlite 11.0.1, xUnit 10.x) + 외부 실행 파일(ffmpeg 9.0.1 GPL — 개발 전용 명시, fpcalc 1.6.2 LGPL) + 라이선스
2. **SBOM drift 테스트**: sbom JSON 파싱 — 필수 구성요소·버전 존재 검증(의존성 갱신 시 SBOM 동기화 강제)
3. `scripts/publish-offline.ps1`: dotnet publish self-contained win-x64 → dist/ + 의존성 manifest(SHA-256) 생성, ffmpeg/fpcalc 번들 주의사항 출력
4. `docs/recovery.md`: 저널 기반 복구(Recovery.ReconcileAll·Restore), RECOVERY_REQUIRED/CRITICAL 의미, fail closed 원칙
5. `docs/user-guide.md`: 스캔(읽기 전용)→결과 해석(한글 라벨)→승인 격리→복구 흐름

## 검증 조건 (완료 판정, TDD)

RED(SBOM 테스트 실패)→GREEN:
1. sbom JSON 구문 유효(CycloneDX specVersion 1.5, bomFormat)
2. 필수 구성요소 존재(Avalonia 12.2.1, Microsoft.Data.Sqlite 11.0.1, ffmpeg 9.0.1, fpcalc 1.6.2)
3. publish 스크립트 실행 성공 — exe 생성, manifest 기록
4. 복구·사용자 문서 존재 + 핵심 절차 기술
5. clean VM/no network 부분 검증(로컬 캐시 publish), 클린 VM 미실측 명시
