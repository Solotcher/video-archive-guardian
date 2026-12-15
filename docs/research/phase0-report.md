# Phase 0 종합 보고서 — 기술 조사 및 타당성 검증 (TASK-006)

- 보고일: 2026-12-15 | PRD v1.0 기준 | 작성: AI 에이전트 (GLM-5.3-Flash)
- 범위: 사용자 지시 1~8번 및 PRD T000~T003. **프로그램 구현은 시작하지 않음.**
- 문서 지도: 분석=`PRD-analysis.md`, 오픈소스=`opensource-survey.md`, 디코딩 실측=`ffmpeg-decode-paths.md`, 지문·인덱싱=`fingerprint-indexing.md`, 환경=`local-environment.md`, 위험=`risk-register.md`, 결정=`docs/adr/`

## 1. 조사 결과 요약

| 작업 | 결과 | 커밋 |
|---|---|---|
| TASK-000 저장소 초기화 | 문서 구조·PRD 등록·위험 register·의존성 후보표·STATUS/체크포인트 체계 | 64bbe9e |
| TASK-001 PRD 분석 | INV-01~07 해석, INV-01·03·04를 기술 선택 1차 필터로 지정, Phase 0 Gate 정의 | 834c6f9 |
| TASK-002 오픈소스 검증 | 5개 프로젝트 릴리스·라이선스 원문 확인, 재사용 판정 | 7f92d38 |
| TASK-003 디코딩 실측 | CPU vs D3D11VA 48회 합성 데이터 측정 + 지문 일관성 원인 분리 | 410e1c0 |
| TASK-004 지문·인덱싱 타당성 | 지문 스택 확정, PRD 규모 계산 검산 일치, audfprint MIT | b7ac3b2 |
| TASK-005 ADR | 5건 작성 (제안 상태) | 0532e5d |

## 2. 확인된 사실 (원문 검증 / 실측)

1. **라이선스**: VDF **AGPL-3.0**, Czkawka core/CLI/GTK GUI **MIT**(Krokiet GPL-3.0-only), Similario CLI/Core **MIT**(GUI GPL-3.0), ThreatExchange **BSD-3-Clause**, Chromaprint **LGPL 2.1**(FFmpeg 기반 빌드), audfprint **MIT** — 전부 LICENSE 원문 직접 확인.
2. **릴리스 상태**: VDF v4.1.1(2026-09-25), Czkawka 12.0.2(2026-09-09), Similario **릴리스 0건**(0.2.1, 5개월 무활동), ThreatExchange PDQ/vPDQ/TMK **rolling main**, Chromaprint v1.6.2(2026-10-15).
3. **기능 사실**: VDF CLI+오디오 부분 클립(offset), Czkawka 12.0이 영상 엔진을 **similario_core로 교체**, Similario CLI JSON에 **SubClip offset_ms** 포함, vPDQ **Python 바인딩 Windows 미지원**, fpcalc **-length 기본 120초**, fpcalc 완전 오프라인.
4. **디코딩 실측**(ffmpeg 9.0.1, RX 7600, 60초 합성): D3D11VA hwaccel 실사용 확인. **HEVC 1080p만 GPU 1.39~1.50× 이득**, H.264·AV1·seek 희소는 CPU 1.3~2.3× 우위. 폴백 0건.
5. **지문 일관성**: D3D11VA 다운로드 출력은 `nv12(csp:unknown)` — raw yuv420p 비교 **PSNR=inf(비트 동일)**. PNG 비교 37.9dB는 색공간 태그 차이에 의한 RGB 변환 차이. → **정규화 명시 고정(format/setparams)이 지문 일관성의 핵심**.
6. **규모 계산 검산**: PRD §11.2 수치(10k×2h, 5초 간격 → 14.4M 지문, raw 576MB) 정확. posting 오버헤드 "수배" 주장 타당.
7. **로컬 환경**: ffmpeg 9.0.1 gyan.dev **GPL v3** 빌드(d3d11va/amf/chromaprint/libvmaf 활성) 설치 확인.

## 3. 미검증 가정 (실측 전, 계속 추적)

1. PDQ 해밍 임계값(≤31 공식 권장)이 방송 도메인 합성 변형 셋에서의 실제 precision/recall — **임계값은 안전 threshold가 아님**.
2. Chromaprint의 방송 대사·무음·공통 BGM 판별력(음악 중심 설계 한계, R-12).
3. Similario 어댑터의 recall/offset 정확도와 장기 유지보수 가능성(무릴리스·저활동, R-11).
4. 4K·10bit·4:2:2·실제 방송 TS 프로파일에서의 D3D11VA 지원 범위와 성능(60초 720p/1080p 합성만 실측).
5. 10k~50k 규모의 인덱스 메모리/속도, 다중 HDD 병행 스케줄링 효과 — 구현 단계 벤치(T040/T070) 필요.
6. .NET 10/Avalonia 지원 정책·버전 — 구현 착수 시 재확인 후 고정.
7. 경계 정밀도(median ≤0.5s 목표), 희소 샘플링의 짧은 고유 구간 미탐률 — 정답셋 구축 후 측정.

## 4. 기술적 위험 및 해결 방안

`risk-register.md` 전체 참조. 핵심:

| 위험 | 해결 방안 | 상태 |
|---|---|---|
| R-01 희소 샘플링 미탐 → 원본 손실 | Unknown 구간 보존, 비바이트 자동 처리 금지(INV-01/04), Deep 모드·경계 검증 | 설계 반영 |
| R-03 VDF AGPL | 코드 결합 배제 확정, 외부 비교 도구 한정(삭제 플래그 미호출) | **완화됨** |
| R-11 Similario 성숙도 | 버전 고정 + 합성 PoC 통과를 채택 조건으로 | 열림(조건부) |
| R-13 vPDQ Windows 미지원 | PDQ 프레임 해시 + VAG 자체 시간 정렬로 대체 | **완화됨(방향 결정)** |
| R-04 FFmpeg GPL 빌드 | 배포용은 LGPL 구성 빌드 기본안(ADR-0005), 번들 시 의무 명시 | 열림(ADR 제안) |
| R-05 GPU 지문 일관성 | 정규화 명시 고정 + 동일 경로 원칙 + 실패 시 CPU 고정 | **실측으로 완화** |
| R-06 인덱스 규모 | C# 분할 역색인 + blob segment 분리, FAISS 후속 | 설계 반영 |
| R-12 Chromaprint 120초 제한 | -length 명시 필수 + 방송 도메인 검증 | 옵션 확인됨 |

## 5. 권장 기술 스택 최종 (ADR-0001~0005, 전부 "제안" 상태)

- **재사용**: 혼합 신규 개발 — VDF는 비교 기준 전용, Similario는 조건부 어댑터 PoC, 판정 파이프라인은 자체 구현.
- **앱**: C# / .NET 10 LTS / Avalonia MIT / MVVM / xUnit.
- **지문**: PDQ(C++ 어댑터) 1차 + pHash 보조 + Chromaprint raw(-length 명시) / 오디오. 3D-DCT 실험 대안. vPDQ·TMK·랜드마크는 초기 범위 제외.
- **시간 정렬·구간**: VAG 자체 구현(offset 투표→RANSAC→piecewise→로컬 정렬, 후보 창 한정).
- **디코딩**: CPU 기본 + D3D11VA는 HEVC 연속 분석 한정 보조 + 런타임 probe/fallback.
- **정규화**: 지문 전 색공간·레인지·포맷 명시 고정 (실측 근거).
- **저장·인덱스**: SQLite WAL + segment blob + C# 분할 역색인(IDF·상한·overflow 기록), FAISS 후속.
- **도구 고정**: FFmpeg/ffprobe/fpcalc 등 버전·빌드 출처·SHA-256 manifest (`third_party/`, 승인 후 작성).

## 6. Phase 0 Gate 충족 여부 (PRD-analysis §6)

| Gate 조건 | 충족 여부 |
|---|---|
| 1. 기존 도구 태그/릴리스·라이선스·기능 고정 문서 | ✅ opensource-survey.md (원문 기반) |
| 2. 재사용 Gate 평가 문서화 | ✅ opensource-survey.md §2~3 + ADR-0001 |
| 3. FFmpeg CPU/D3D11VA 비교 절차·측정 | ✅ ffmpeg-decode-paths.md (합성 데이터 실측 + 절차·기록 항목 문서화) |
| 4. ADR 작성(근거·대안·fallback) | ✅ ADR-0001~0005 (제안 상태 — 승인 필요) |
| 5. 확인/미검증/위험 구분 종합 보고서 | ✅ 본 문서 + risk-register |
| 6. 금지 사항 준수(구현 착수·원본 접근 없음) | ✅ 합성 데이터만 사용, src/tests 미생성 |

## 7. 승인 요청 사항

1. **ADR-0001~0005 수락 여부** (특히: VDF 포크 배제, Similario 조건부 PoC, CPU 디코딩 기본, LGPL FFmpeg 배포 기본안).
2. **Phase 1 착수 범위**: 승인 시 PRD T010(Domain)부터, 이 문서의 미검증 가정 1~3을 정답셋/합성 변형 셋으로 측정하는 작업을 병행할지 여부.
3. `third_party/` dependency lock manifest 작성 승인 (버전·SHA-256 고정).

**사용자 승인 전까지 Phase 1 구현을 착수하지 않는다.**
