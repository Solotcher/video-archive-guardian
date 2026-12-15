# TASK-000: 저장소 초기화 및 문서 기반 구조

- 상태: **완료** (2026-12-15)
- 선행: 없음 (PRD T000에 대응)

## 목표

PRD v1.0을 마스터 요구사항으로 등록하고, Phase 0 진행을 위한 문서 구조·상태 추적·안전 기록 체계를 만든다.

## 허용 수정 범위

- `.gitignore`, `docs/` 하위, `logs/work.log` 신설
- 전역 로그 규칙 표(`rules_mcp_logging.md`)에 VAG 프로젝트 1행 등록 (규칙 §21 "신규 프로젝트 대응")

## 금지 항목

- `src/`, `tests/` 생성 및 어떤 코드 구현 (사용자 승인 전 금지)
- 실제 영상 파일의 추가·수정 (영상 파일은 `.gitignore`로 차단)

## 산출물 및 검증

| 산출물 | 검증 |
|---|---|
| git 저장소 (main 브랜치) | `git status` 정상 |
| `docs/PRD.md` | 원본 `Video_Archive_Guardian_PRD_v1.0.md`와 동일 내용 복사 (원본 보존) |
| `docs/STATUS.md` | PRD §20.4 템플릿 준수 |
| `docs/research/risk-register.md` | 위험 ID·완화책 표 존재 |
| `docs/research/dependency-candidates.md` | 후보·라이선스·검증 상태 표 존재 (미검증 명시) |
| `logs/work.log` | 룰 §21 7필드 형식 첫 항목 기록 |
| 커밋 | `git log` 1개 이상, 커밋 메시지에 TASK-000 명시 |

## 비고

- git 사용자 정보는 저장소 로컬로만 설정 (`VAG Agent <vag-agent@local>`). 전역 설정 건드리지 않음.
- `src/`, `tests/`, `fixtures/`는 TASK-003 PoC 또는 구현 승인 시점에 생성 (YAGNI).
