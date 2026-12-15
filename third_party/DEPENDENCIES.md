# Dependency Lock Manifest (의존성 고정 목록)

- 생성: 2026-12-15 | 승인 기준: ADR-0001~0005 (2026-12-15 사용자 승인)
- 원칙: 모든 외부 도구는 버전·출처·SHA-256 고정. 임의 최신 버전 추종 금지. 갱신은 ADR 개정 + 본 manifest 갱신으로만.
- 검증 상태: `고정` = 해시까지 확인 / `선정` = 버전 확정, 바이너리 미확보 / `미정` = 후속 결정

## 확정 (로컬 검증 완료)

| 도구 | 버전 | 출처 | 용도 | SHA-256 | 상태 |
|---|---|---|---|---|---|
| ffmpeg.exe | 9.0.1 full_build | gyan.dev (WinGet: Gyan.FFmpeg) — GPL v3 구성 | 영상 디코딩·프레임 추출 (ADR-0003/0005) | `57C56E369D5B4873B4D93FC1A1D833CB7CD8BC9325C14B05C34CE60B22842D8A` | 고정 (개발 환경) |
| ffprobe.exe | 9.0.1 full_build | 동일 패키지 | 메타데이터 프로브 (L1) | `AFE05347CAAABE479B3C4EAE71992B6EC1E11C57266A1D665DEB0F9FE9847208` | 고정 (개발 환경) |

- 실제 경로: `<LOCALAPPDATA>\Local\Microsoft\WinGet\Packages\Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe\ffmpeg-9.0.1-full_build\bin\`
- 라이선스 주의: 이 빌드는 GPL v3 — **개발/PoC 내부 사용 무관**, 번들 배포 시 LGPL 구성 빌드로 교체(ADR-0005) 또는 GPL 의무 수용.

## 선정 (버전 확정 — Phase 1에서 확보 후 해시 기록)

| 도구 | 버전 | 출처 | 용도 | 비고 |
|---|---|---|---|---|
| fpcalc (Chromaprint) | v1.6.2 (2026-10-15) | github.com/acoustid/chromaprint releases | 오디오 지문 (ADR-0003) | **확보 완료** (2026-12-15): zip `B74369726676670AF3AB0EADFF45F960CF969FDF4A87A971BA37EAF8D530E874`, fpcalc.exe `1FFF0E00387AE96EB461F9913511E3ADFD4F634CF80C67C761FC88F69027251E` — FFmpeg 기반 빌드 확인(`FFmpeg Lavc62.11.100`, LGPL), FFTW3 아님 ✓ |
| .NET SDK | 10 (LTS) | dotnet.microsoft.com | 앱 빌드 (ADR-0002) | **10.0.405 설치 완료** (winget, 2026-12-15 사용자 승인) |

## 라이브러리 (구현 단계 패키지 고정 대상 — NuGet 버전은 착수 시 확정)

| 라이브러리 | 용도 | 라이선스 | 상태 |
|---|---|---|---|
| Avalonia | GUI (ADR-0002) | MIT | **12.2.1 고정** (+Avalonia.Desktop·Avalonia.Themes.Fluent 12.2.1, T060 2026-12-15) |
| Microsoft.Data.Sqlite | 저장 (ADR-0004) | MIT | **11.0.1 고정** (T011, 2026-12-15) |
| xUnit (+ runner) | 테스트 | Apache-2.0 | 미정 (T010) |

## 재사용 비교 도구 (번들 금지 — 사용자 별도 설치 방식)

| 도구 | 기준 버전 | 라이선스 | 용도 |
|---|---|---|---|
| Video Duplicate Finder | v4.1.1 | AGPL-3.0 | 정답셋 비교 기준 전용 (CLI `--action` 미호출) |
| Czkawka CLI | 12.0.2 | MIT (core) | 비교 기준 보조 |

## 알고리즘 소스 (커밋 고정 대상 — 사용 시점에 SHA 확정)

| 소스 | 기준 | 라이선스 | 용도 |
|---|---|---|---|
| ThreatExchange PDQ (pdq/cpp) | rolling main — 채택 시 커밋 SHA 고정 | BSD-3-Clause | 영상 프레임 지문 참조 구현 (ADR-0003) |
| Similario (similario_core/cli) | 크레이트 0.2.1 — PoC 시 커밋/크레이트 고정 | MIT (Core/CLI) | 조건부 어댑터 PoC (ADR-0001) |
| audfprint | 알고리즘 문헌 참조 | MIT | 오디오 랜드마크 (후순위) |

## 갱신 절차

1. 도구 교체/업데이트 필요 시: 해당 ADR 재검토 → 본 manifest 갱신 → 새 SHA-256 기록 → 검증(PoC 재실행) 후 커밋.
2. 해시 불일치 발견 시: 해당 도구 사용 중단(fail closed) 및 재확보.
