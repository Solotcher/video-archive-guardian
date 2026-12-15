# ADR-0002: 언어·GUI 프레임워크

- 상태: **제안** (Phase 0 보고 후 사용자 승인 시 수락)
- 날짜: 2026-12-15 | 근거: PRD §4, §20.2 T003

## 맥락

앱 본체의 언어·GUI를 결정해야 한다. 요구: Windows 11 우선, 로컬·오프라인, 관리자 권한 불필요, 한국어 UI, 격리된 워커 프로세스, 무료 배포.

## 결정

- **C# / .NET 10 LTS / Avalonia (MIT) / MVVM**, 테스트는 xUnit.
- 고성능 모듈(Rust 코어: similario_core 등)은 **외부 프로세스 어댑터로만** 연계 — 프로세스 내 FFI 결합 금지(장애 격리 + 라이선스 명확성).
- 재생: 초기 FFmpeg 썸네일 + 사용자 지정 외부 플레이어, libmpv는 후속 검토(P2).

## 근거

- .NET 10 LTS 지원 종료 2028-11-14 (PRD 기록 [확인] 기반 — 구현 착수 시 지원 정책 페이지 재확인 후 고정).
- Avalonia MIT: 무료 배포·크로스플랫폼 확장 여지. Krokiet가 Slint 요건으로 GPL-3.0 강제된 사례(TASK-002 확인)는 GUI 라이선스 선택의 중요성을 보여줌.
- Windows 파일 API(FILE_ID_INFO 등)·비동기·테스트 생태계 적합성.

## 대안 (기각·보류 이유)

- WPF: Windows 전용 — 향후 크로스플랫폼 불가, Avalonia PoC 실패 시 대안으로만.
- Rust + Slint/egui: 성능 좋으나 GUI·재생·Windows 안전 API 개발비 과다, Slint 라이선스 주의 — 코어 모듈만 후보.
- Python+PySide6: 배포·인덱스·GUI 안정성 부담 — 실험 도구로 한정.
- C+++Qt: 메모리 안전·유지 비용 — 기각.

## 실패 시 fallback

- Avalonia PoC(구현 단계 최초 UI 작업)에서 블로커 발생 시 WPF 전환 — ADR 개정 필요.
- .NET 10에 결함 발견 시 .NET 8 LTS로 하향(지원 종료 2026-11이라 신규 착수는 부적합 — .NET 12 LTS 확인 후 결정).
