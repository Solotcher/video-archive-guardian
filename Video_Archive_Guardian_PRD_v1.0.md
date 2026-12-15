# Video Archive Guardian (VAG)
## 콘텐츠 기반 중복 영상 판별 및 최적 원본 보존 프로그램 — 상세 PRD v1.0

- 작성일: 2026-12-15 (KST)
- 상태: 기술 조사 완료 범위에 기반한 설계안 / 구현·실측 전
- 대상: Windows 11 x64, Ryzen 5 5600X, RAM 64GB, Radeon RX 7600 8GB, 복수 HDD
- 프로젝트명: 임시명. 공개 전 상표·동명 프로젝트 확인 필요.
- 문서 규칙: **[확인]** 공개 문서에서 확인한 사실, **[설계]** 구현 요구사항 및 선택, **[가정/검증]** 초기 목표·실측 필요 사항. 수치는 별도 표시가 없는 한 설계값이지 실측 결과가 아니다.
- MUST: 필수, SHOULD: 권장, MAY: 확장 기능. P0는 안전·정확성, P1은 핵심 사용성, P2는 확장이다.

## 목차

1. 목적·제품 범위 / 2. 기존 솔루션 조사 / 3. 재사용 전략 / 4. 기술 스택 / 5. 아키텍처 / 6. 분석 단계 / 7. 지문 및 후보 검색 / 8. 부분 중복·타임라인 / 9. 품질 분석 / 10. 보존 결정 / 11. GPU·I/O·성능 / 12. 데이터 모델 / 13. UI·작업 흐름 / 14. 파일 안전·복구 / 15. 모듈 명세 / 16. MVP·로드맵 / 17. 테스트 / 18. 평가 및 출시 기준 / 19. 라이선스·한계 / 20. AI 에이전트 작업 지시 / 부록. 출처

---

## 1. 목적 및 제품 범위

### 1.1 문제 정의

수년간 수집한 방송 녹화 파일은 파일명, 녹화 시각, 확장자, 인코딩 설정이 일관되지 않는다. 동일 방송이 여러 번 저장되고, 일부 버전은 앞뒤가 잘렸거나 중간 구간이 빠졌으며, 화질이 낮은 긴 녹화와 화질이 높은 짧은 녹화가 함께 존재할 수 있다. 저장 공간 절약과 원본 보존은 서로 다른 최적화 문제다.

본 제품은 파일 단위 동일성, 콘텐츠 구간의 동일성, 품질 우위, 실제 제거 가능성을 각각 판정한다. 데이터 손실 방지가 저장 공간 확보량·처리 속도보다 우선한다. 영상이 중복이라는 판정만으로 파일 이동 또는 삭제를 허용하지 않는다.

### 1.2 사용자 및 환경

- 1차: 개인 방송 아카이브 운영자. 수 TB 이상, 수십 분~수 시간 영상, 복수 HDD, 불규칙한 파일명.
- 2차: 일반 영상 수집가, 개인 미디어 보관자, 영상 편집 자료 관리자.
- 1차 입력 포맷: MP4, MKV, TS, FLV, MOV, WebM, AVI, M4V, WMV. H.264, HEVC, VP9, AV1 등 실제 빌드가 지원하는 디코더를 검증하고 나머지는 지원 여부를 표시한다.
- 로컬·오프라인 실행. 로그인, 서버, 텔레메트리, 유료 모델/API 불필요. 초기 설치의 의존성 다운로드는 선택이며 오프라인 설치 경로도 제공한다.
- 관리자 권한 불필요 원칙. 원본에 쓰기 접근하지 않는 분석 모드. 한국어 UI 우선, 문자열 리소스 분리.

### 1.3 범위 및 제외

포함: 인벤토리, 정확 중복, 콘텐츠 중복, 구간 그래프, 품질 근거, 보존 계획, 미리보기, 보고서, 격리/복구, 증분 실행.

제외: 원본 재인코딩, 임의 자르기/이어붙이기, 메타데이터 수정, 자동 파일명 정리, NAS 서버/클라우드 동기화, 얼굴 식별, 영상 내용 의미 검색, 저작권 판단. 향후 병합본 생성이 필요해도 별도 프로젝트/명시적 승인 기능으로 분리한다.

### 1.4 핵심 불변조건

- INV-01: 확인되지 않은 구간은 중복 구간이 아니다. 미분석/불명확 구간을 0초로 반올림하지 않는다.
- INV-02: 고유 영상·오디오·자막·기타 보존 대상 정보가 있는 파일은 자동 처리 금지.
- INV-03: 최종 보존 파일은 직접 검증된 관계로 해당 후보의 전체 보존 범위를 뒷받침해야 한다. 그룹 소속만으로 충분하지 않다.
- INV-04: 기본값은 읽기 전용 분석 및 드라이런. 자동 처리는 명시적 옵트인, 영구 삭제는 별도 명시적 승인(초기 버전에서는 미지원).
- INV-05: 파일 경로, 파일 ID, 바이트 무결성, 검증 정책 버전, 보존 대상 존재 여부가 변경되면 기존 처리 승인 무효.
- INV-06: 격리·복구·정리 실패는 보존 우선 상태로 귀결. 의심스러우면 양쪽 유지.
- INV-07: 백업으로 지정된 복제본 및 최소 복제 정책은 중복 여부와 무관하게 보존한다.

## 2. 기존 솔루션 조사

[확인] 아래는 조사일에 열람한 프로젝트 README·공식 문서의 기능 설명이다. 소스 전수 감사, 실제 실행, 수 TB 벤치마크는 실시하지 않았다. 현재 기본 브랜치 기능과 실제 배포 릴리스가 다를 수 있으므로 Phase 0에서 태그/커밋과 기능을 고정한다.

| 프로젝트 | 조사된 기술·기능 | 활용 가치 | 확인되지 않았거나 별도 개발할 영역 |
|---|---|---|---|
| [Video Duplicate Finder (VDF)](https://github.com/0x90d/videoduplicatefinder) [S1] | FFmpeg, 영상 유사도, pHash, 오디오 기반 부분 클립 및 영상 교차 확인, 선택적 로컬 임베딩 기반 변형/무음 클립 탐지, CLI/GUI | 가장 가까운 비교 기준. 사본 샘플로 먼저 검증 | 고유 구간의 보존 증명, 모든 트랙·다대다 관계, 아카이브 수준 품질 우위·저널 복구 보장은 미확인. AGPL-3.0 |
| [Czkawka/Krokiet](https://github.com/qarmin/czkawka) [S2] | 파일 해시, 유사 영상/음원, 영상 시그니처 캐시; 현재 문서에 시간창 및 클립 모드 | 정밀도·캐시·대규모 스캔 비교 기준 | 라이선스가 크레이트/GUI별로 달라 재사용 범위 확인 필요. 품질 보존 및 전체 구간 증명 미확인 |
| [Similario](https://github.com/qarmin/similario) [S3] | Rust, 시공간 3D-DCT 해시, 클립 정렬, 대표본 검증 그룹화 | MIT 코어/CLI 우선 재사용 후보. 외부 프로세스 어댑터 검토 | 새 프로젝트로 실제 안정성·대용량 인덱싱·구간 출력 API 검증 필요. GUI 전체 GPL-3.0 |
| [Video simili duplicate cleaner](https://github.com/theophanemayaud/video-simili-duplicate-cleaner) [S4] | 콘텐츠 비교 및 중복 검토 도구 | 비교 UI 참고 | 장시간 오디오·구간 매칭 및 안전성 검증 미확인 |
| [vid-fp](https://github.com/Danielnara24/vid-fp) [S5] | Rust/FFmpeg, 키프레임 지문, 중복/클립 탐지 | 빠른 후보 추출 방식 비교 | 저장소 성숙도, 키프레임 간 누락, 품질·격리 정책 검증 필요 |
| [DupFinder](https://github.com/burnersen/DupFinder) [S6] | Windows 로컬 UI, 지각 해시, FFmpeg, 휴지통 처리 | Windows 배포/리뷰 UX 비교 | GPL-3.0-only, 부분 구간 및 원본 보존 증명 미확인 |
| [Meta ThreatExchange PDQ/vPDQ/TMK](https://github.com/meta/ThreatExchange) [S7] | PDQ 프레임 해시, vPDQ 구간/클립 유사성, TMK 전체 유사성 | 재사용 우선 알고리즘 라이브러리, BSD | 순서·반복·경계·품질·파일 안전 로직은 독립 구축 |
| [Chromaprint](https://github.com/acoustid/chromaprint) [S8] / [audfprint](https://github.com/dpwe/audfprint) [S9] | 오디오 지문 생성 / 스펙트럼 랜드마크 기반 매칭 | 오디오 교차 증거 및 오프셋 후보 | 방송 BGM·무음·오디오 교체 문제 검증; 네트워크 조회 불필요 |

**기존 프로그램 즉시 활용:** 분석 전용으로 사본 50~200개를 VDF와 Czkawka 계열에 입력하고 결과를 본 제품의 정답셋·비교 기준으로 사용한다. 기존 도구의 자동 삭제 기능은 실제 원본에 적용하지 않는다.

## 3. 기존 프로젝트 활용·확장 vs 신규 개발

| 전략 | 장점 | 단점 | 판단 |
|---|---|---|---|
| 기존 앱 그대로 사용 | 가장 빠른 도입 | 핵심 안전·품질·구간 정책을 통제하기 어려움 | 사전 조사 및 후보 탐지용 |
| VDF 포크 | GUI·CLI·스캔 재활용 | AGPL 준수, 기존 상태 모델/그룹 로직 개조, 장기 유지보수 및 구간 보존 요구 적합성 불확실 | 전체 포크는 보류. 라이선스 수용 및 Phase 0 비용 비교 시 재검토 |
| Similario 코어 활용 | MIT 코어 후보, 시공간 지문, Rust 성능 | 외부 ABI/CLI, 프로젝트 성숙도 및 구간 증거 내보내기 검증 필요 | 어댑터 PoC 우선 |
| 혼합 신규 개발 | 독립 데이터 모델, 안전 설계, 공개 라이선스 유연성 | UI 및 보존 로직 개발 비용 | 권장 |
| 완전 신규 알고리즘 | 모든 내부 통제 | 불필요한 디코더·신호처리 재발명, 검증 비용 | 배제 |

재사용 판단 Gate: 동일 테스트 코퍼스에서 정확도, 경계 오차, 속도, 피크 RAM, 시간 위치 증거, 라이선스, 오프라인 실행, 버전 고정, 장애 격리를 평가. 최소한 지문·오프셋·개별 증거를 출력할 수 있어야 내부 판정에 사용 가능하다. 출력 불충분 시 독립 비교 도구로만 유지. 외부 도구의 보존 추천/삭제 기능은 호출하지 않는다.

## 4. 기술 스택 선정

[확인] .NET 10은 공식 LTS이며 2028-11-14까지 지원 예정 [S10]. Avalonia 기본 프레임워크 MIT [S11]. FFmpeg 빌드에 따라 LGPL/GPL 등 의무가 달라진다 [S12].

| 후보 | 장점 | 단점 | 결정 |
|---|---|---|---|
| C#/.NET + Avalonia | Windows 파일 API·비동기·테스트·GUI, 향후 크로스플랫폼 | 영상 임베딩·재생 네이티브 연동 필요 | 1차 선정 |
| C#/.NET + WPF | Windows 네이티브 UI, 성숙 | 타 OS 확장 어려움 | Avalonia PoC 실패 시 대안 |
| Rust + Slint/egui | 네이티브 성능·메모리 안전, 기존 Rust 코어 연계 | GUI·재생·Windows 안전 API 개발비, Slint 라이선스 주의 | 고성능 모듈 후보 |
| Python + PySide6 | 실험·신호처리 생태계 | 배포·런타임·라이선스·대규모 인덱스 및 GUI 안정성 관리 | 실험 도구로 한정 |
| C++ + Qt | 미디어 라이브러리 직접 통합 | 메모리 안전·빌드 및 에이전트 유지 비용 | 핵심 앱에는 보류 |

### 4.1 권장 조합 (Phase 0 검증 전 잠정 결정)

- 앱: C# / .NET 10 LTS / Avalonia MIT 범위 / MVVM. 무료 코어 컨트롤만 사용. 테스트는 xUnit 또는 동급 도구.
- 영상 입출력: FFmpeg·ffprobe 외부 실행 파일(절대경로, 버전/해시 고정). 프로브 JSON, 제한된 raw frame pipe, PCM pipe. 자체 코덱 구현 금지.
- 영상 지문: PDQ C++ BSD 구현을 얇은 워커 어댑터로 사용 검토. 64비트 pHash 또는 dHash는 베이스라인/보조. vPDQ, Similario 코어는 비교 실험 후 활용 결정.
- 오디오: Chromaprint raw 시퀀스(로컬 fpcalc 또는 라이브러리), 필요 시 audfprint 기반 랜드마크 검색. 의존성별 라이선스 재검증.
- 저장: SQLite + Microsoft.Data.Sqlite 후보. SSD에 메타데이터/지문/썸네일. 인덱스는 초기 C# 메모리 제어형 분할 버킷/역색인, 규모 테스트 후 FAISS CPU binary index 선택 가능 [S13].
- 미디어 플레이어: 초기 FFmpeg 생성 썸네일 + 사용자 지정 외부 플레이어, 후속 libmpv IPC/임베딩 검토. 배포 빌드 라이선스 확인 [S14].
- 품질: FFmpeg 필터와 VMAF(참조가 있을 때) 재사용. 무참조 특성은 CPU 중심.
- 패키징: Windows x64 self-contained ZIP 우선, 추후 설치 프로그램. 오프라인 도구 번들/사용자 지정 경로. 자동 다운로드 기본 비활성.
- 인덱스·GPU 라이브러리·재생·GUI는 교체 가능한 인터페이스로 격리. Phase 0 ADR 승인 후 버전 잠금 파일 작성. 임의 최신 버전 추종 금지.

## 5. 시스템 아키텍처

```mermaid
flowchart TD
    UI[Desktop UI / CLI] --> API[Application Orchestrator]
    API --> J[Persistent Job Scheduler]
    J --> D[Drive Scanner / Identity]
    J --> F[FFprobe / Exact Hash]
    J --> W[Isolated Media Workers]
    W --> V[Visual Fingerprint]
    W --> A[Audio Fingerprint]
    V --> I[Candidate Index]
    A --> I
    I --> M[Temporal Matcher]
    M --> E[Interval Verification]
    E --> Q[Quality / Track Analysis]
    Q --> P[Retention Planner]
    P --> R[Review / Dry Run]
    R --> S[Safe Operation Executor]
    S --> L[Recovery / Audit Journal]
    J --> DB[(SQLite + Cache)]
    M --> DB
    P --> DB
    L --> DB
```

논리적 모듈 구조는 단일 제품·독립 워커 프로세스이다. 초기에는 로컬 웹 서버, Docker, 메시지 브로커 불필요. UI는 DB에 직접 쓰지 않으며 애플리케이션 서비스만 호출한다. 분석 워커는 원본 읽기 권한만 사용하고, 실제 파일 변동 작업은 독립 Executor만 허용한다. 미디어 도구의 비정상 종료, 메모리 누수, 악성/손상 미디어 오류가 전체 GUI 종료로 전파되지 않도록 한다. 작업 메시지는 버전 필드, job_id, file_version_id, deadline, input path, 정책 해시, 출력 검증값을 포함한다.

## 6. 다단계 분석 파이프라인

| 단계 | 입력 → 출력 | 주요 규칙 |
|---|---|---|
| L0 수집 | 경로 → 파일 식별자·크기·수정 시각·볼륨·상태 | 중복 루트, 하드링크, 재분석 지점, 사용 중 파일 처리 |
| L1 메타데이터 | ffprobe → 트랙·PTS·길이·코덱·회전·SAR/DAR 등 | 컨테이너 duration은 힌트; 파일명/날짜로 제외하지 않음 |
| L2 정확 해시 | 동일 크기 그룹 → 부분 해시 → SHA-256 전체 | 다른 크기는 exact만 제외. 동일 해시는 처리 전 바이트 비교 옵션/필수 안전 정책. 부분 해시는 증명 아님 |
| L3 희소 영상 지문 | 구간 샘플 → PDQ/pHash + 타임스탬프 | 전체 길이에 고르게 분산; 앞뒤 포함. 정적/검은 화면 저가중치 |
| L4 오디오 및 시간창 | PCM → 원시 지문/랜드마크, 영상 window | 서로 다른 길이 포함 전역 후보 검색. 느린 모드는 연속 읽기 |
| L5 정렬 | 후보 + 시점 히트 → offset/scale, 다구간 map | 순서와 일관성, 반복 구간·다중 가설 유지 |
| L6 정밀 검증 | 대응 구간 → verified/unique/unknown, 트랙 비교 | 경계·내부 간격·손상·누락 확인, 고유 정보 보존 |
| L7 품질 | 정렬된 샘플 → 특성·우위·근거 | 품질 평가와 콘텐츠 일치 신뢰도 분리 |
| L8 보존 계획 | 직접 검증된 증거 → keep/review/eligible | 그래프, 보호 정책, 의존성 재검증 |
| L9 파일 처리 | 사용자 승인 계획 → 격리·복구 로그 | 드라이런 기본, 영구 삭제 별도 |

L2~L4는 스케줄러가 HDD 순차 읽기·캐시 상태에 맞춰 재배치할 수 있다. 빠른 모드에서 후보가 없다는 것은 현재 샘플 기준이며 고유성의 증명은 아니다. 전체 길이와 무관한 짧은 클립 탐지를 위해 빠른 스캔에서도 길이 필터를 전역 하드 필터로 사용하지 않는다. Deep 모드는 정밀 후보 확장을 위해 시간 전역을 더 촘촘히 분석하고, 파일 전체 디코딩은 필요한 파일·보존 후보 검증에서 허용한다. 동일 SHA-256/바이트 확인된 중복 파일은 영상 분석을 대표 파일에 공유할 수 있다.

## 7. 영상·오디오 지문과 후보 검색

### 7.1 지문 기술 비교

| 기술 | 장점 | 약점 | 용도 |
|---|---|---|---|
| SHA-256 | 바이트 동일성에 강함 | 재인코딩·컨테이너 변경 모두 다른 값 | 정확 중복 |
| dHash / pHash | 저비용, 리사이즈/압축 변화에 비교적 견고 | 정적인 방송 화면·레이아웃 반복 충돌, 크롭 | 베이스라인 / 보조 |
| PDQ 256-bit [S7] | 프레임 단위 해시 및 특징량 지표 | 극단적 변형, 정적 화면, 순서 자체는 표현 못함 | 1차 영상 지문 |
| vPDQ [S7] | 프레임 집합 기반 클립 유사성 | 후보 전수 비교 비용, 순서·경계 정밀 보존 판정 추가 필요 | 비교·후보 생성 |
| TMK+PDQF [S7] | 고정 길이 전체 지문, 인덱스 검색 | 부분 클립 요구에 부적합 | 동일 길이 후보 보조 |
| 3D-DCT [S3] | 시간창 내 움직임 표현 | 창 정렬과 샘플링 정책 민감 | 정적 방송 오탐 감소 실험 |
| 로컬 임베딩 (DINOv2 등) | 크롭·미러·변형 후보 확대 | 추론비·유사 장면 혼동·모델 라이선스 | P2 후보 전용, 자동 처리 근거 아님 |
| Chromaprint [S8] | 로컬 PCM 지문, 연속 오디오 비교 | 음악 중심 설계 특성, 무음·대사·공통 BGM 검증 필요 | 1차 오디오 증거 |
| 랜드마크 [S9] | 시간 위치에 기반한 부분 오디오 검색 | 공통 BGM·노이즈·음원 변형 | 대규모 오디오 후보 인덱스 |

### 7.2 샘플링 및 정규화

[설계 초기값; 실험 후 조정]

- Quick: 앞·뒤 경계 포함, 최소 12개 및 최대 256개 대표 프레임/파일, 길이에 따라 등간격; 3~5개 국소 시간창을 추가한다. 4시간 영상에서 이 정도 샘플만으로 짧은 고유 구간을 보장할 수 없다.
- Balanced: 길이 전역 2~5초 간격의 저해상도 지문 또는 시간창 추출. HDD 랜덤 seek와 연속 디코딩의 분기 기준을 실측. 짧은 영상은 더 촘촘하게.
- Deep: 1초 간격 및 장면 경계 강화, 오디오 전역, L6 후보 구간에서 2~5fps 이상 적응 검증. 이 역시 서브초의 차이를 배제하는 완전 증명은 아니다.
- 지문 저장: 프레임 PTS(정수 microseconds), 해시 바이트, 특징량, 정규화 버전, keyframe/scene flags, decode confidence. 샘플의 원래 PTS와 실제 디코딩 시각 구분.
- 해시 입력은 화면 회전·픽셀 종횡비·색공간/범위를 일관되게 정규화하고 종횡비 유지. 원본 전체 프레임 지문을 보존하고, 검은 여백 제거·중앙 크롭 등은 별도 보조 변형 지문. 채팅창·워터마크·자막을 제거한 지문으로 보존 동등성을 증명하지 않는다.
- 영상 내 장면 탐지는 보조. 모든 영상이 정적인 방송일 수 있으므로 장면 전환만으로 샘플을 고르지 않는다.
- PCM: Chromaprint가 요구하는 입력 형식에 맞추어 디코딩. 별도 랜드마크 baseline은 11.025kHz/mono 후보를 실험. 비교용 다운믹스 외에 모든 오디오 트랙의 존재·채널·언어·내용 증거 별도 유지.
- fpcalc 사용 시 기본 분석 길이 제한을 확인하고 전체 길이 또는 명시적 시간창을 사용. 오디오 지문 청크는 경계 overlap 및 원시 시간축 보정, 알고리즘 버전 저장 [S8].

### 7.3 후보 인덱스

- Exact index: size → sampled hash → full SHA-256. 동일 파일 ID는 별도 경로 alias로 취급.
- Visual index: PDQ를 다수 밴드로 분리하거나 시간창 지문을 사용하여 inverted posting(file_version, pts, feature score). 후보만 원래 해시 Hamming 비교. 밴드 경계 때문에 놓치는 근접 해시는 다중 프로브/보조 검색으로 보완하며 recall 측정.
- Audio index: 랜드마크 키 → (file_version, pts), 또는 raw 지문 시간창의 밴드 해시. 후보 히트에 희소도 가중치와 오프셋 투표.
- IDF 방식으로 공통 오프닝·로딩·정적 화면·BGM의 높은 빈도 키를 낮게 가중치; 과도한 posting은 상한 및 overflow 기록. 상한 초과 후보를 고유로 표시 금지.
- 동일 길이 후보는 별도 fast path; 짧은 영상과 긴 영상은 전체 인덱스에서 조회. 파일명, 폴더, 날짜는 정렬/우선순위 힌트만 사용.
- 후보 K 및 posting 상한은 정책별 설정. 사용자 Deep 모드에서는 확대. 후보 생성 누락은 탐지 recall 문제로 계측하며 자동 제거의 근거로 삼지 않는다.
- 10,000개 파일의 무제한 pairwise 비교는 약 4,999만 5천 쌍이므로 금지. 작은 fixture에서만 완전 탐색을 정답 비교에 사용. 모든 후보를 놓치지 않는다는 보장은 하지 않는다.

## 8. 부분 중복 탐지와 구간 그래프

### 8.1 시간 정렬

[설계] 매칭 히트는 (A 시각, B 시각, 시각 유사도, 오디오 근거, 특징량)이다. 먼저 tB − tA의 histogram/vote로 오프셋 가설을 만들고, 강한 히트에서 RANSAC 등으로 tB = a*tA + b를 추정한다. 기본 a≈1, 작은 드리프트 허용. 속도 변형은 후보로는 찾되 자동 보존 처리에서는 제외한다. 비연속 편집·광고 삭제는 여러 piecewise monotonic 구간으로 표현. 좁은 대역의 local sequence alignment/DTW를 후보 창에만 적용하고 전체 4시간 영상 전쌍 DP 금지.

영상 히트는 시간 순서, 서로 다른 의미 있는 프레임 수, 구간 span, 오디오 대응, 반복 가설 간 분리도로 검증. 동일 인트로/정적 게임 UI/동일 BGM이 여러 날 반복되는 경우 offset 우세가 불충분하면 REVIEW. 단순 프레임 일치율이나 A-B/B-C 관계의 추이성만으로 A-C 일치로 간주하지 않는다.

### 8.2 정밀 검증 및 경계

- 후보 범위의 시작/끝에 이분 탐색 또는 짧은 선형 탐색으로 경계를 좁힌다. 샘플 사이를 무조건 연결하지 않으며, 구간 내부 추가 검증과 decode error 검사 필수.
- 오디오 지문 및 시각 지문을 일치시켜 시간축 신뢰도를 높인다. 영상 동일/오디오 상이, 영상 상이/오디오 동일, 무음, 오디오 없음은 각각 구분한다.
- 각 파일 시간축은 반열림 [start_us, end_us). Verified, UniqueObserved, Unknown 세 상태로 partition. UniqueObserved는 지정 비교 범위에 대해 불일치가 검증된 것이며 전 아카이브의 유일성 보장은 아님.
- 컨테이너 실제 패킷·디코딩 범위, 첫/마지막 프레임, 오디오 priming, TS discontinuity, VFR, 프레임 드롭을 고려. 시간축 비정상·드리프트·중간 gap은 Unknown으로 남긴다.
- 짧은 gap 자동 무시 금지. 경계 오차는 화면 표시용 tolerance로 분리하고 제거 가능성 판단에는 보수적인 구간 하한 사용.
- 샘플링 기반 분석은 구간의 내용 동일성이 검증되었다는 확률적 증거이지 바이트/전프레임 동등성의 증명이 아니다. 비정확 파일은 기본 수동 검토.

### 8.3 그룹 및 다대다

노드 = 파일 버전, 에지 = 직접 검증된 MatchSpan 집합. 연결요소는 UI 탐색 그룹일 뿐 삭제 단위가 아니다. A-B, B-C가 일치해도 A-C 직접 확인 없이 삭제 불가. 각 에지는 양 방향 커버리지 및 채널·품질 증거를 가진다.

- Coverage(A | S) = A의 시간축에서 보존집합 S의 직접 검증된 대응 구간을 합집합한 길이 / A의 확인된 전체 길이. Unknown 포함 여부를 별도 표시. 중복 구간을 중복 합산하지 않는다.
- 보존집합 S는 처리 전에 고정하고 모든 삭제 후보가 S의 파일에 직접 대응되는지 검증. 삭제 후보끼리 서로의 대체본이 되면 안 된다. S 보호 예약 후 파일 작업 실행.
- 다대다 보존 후보는 interval set-cover/weighted heuristic으로 제안하되, 비용 최적화는 안전 제약을 통과한 대안 사이에서만 수행. 최적해를 보장하지 않으며 불확실하면 여러 파일 유지.

### 8.4 필수 판정 예시

| 입력 | 결과 |
|---|---|
| A 4h 1080p, B 4h 720p, 영상/오디오 동일 | A 권장. B 수동 검토 후 격리 가능 후보 |
| A 4h, B는 A의 1h~2h 클립 | B의 독자 트랙/오버레이 없고 품질 저하 없음 확인 전까지 보존 |
| A 4h 720p, B 3h 1080p | 고화질 대 저화질 고유 1h 충돌 → 둘 다 유지·검토 |
| A 4h, B 0~2h, C 2~4h | A와 B/C 각각 직접 정렬. B/C 화질 우위이면 모두 유지·검토 |
| A 0~3h, B 2~5h | 1h 중복, 두 영상 모두 고유 구간 → 자동 처리 금지 |
| A와 B 영상 일치, B에 별도 해설/오디오 | 두 파일 보존 |
| A와 B 99.99% 일치, B에 짧은 고유 구간 | 자동 처리 금지 |
| 여러 방송 날짜에 동일 대기화면·BGM | 후보 가능, 본 방송 일치 확인 전 REVIEW 또는 DISTINCT |

## 9. 객관적 품질 평가 및 업스케일링 방어

### 9.1 품질 벡터

파일 크기, 비트레이트, 해상도, 코덱명은 품질의 대리 지표이며 절대 우위로 해석하지 않는다. 동일 콘텐츠의 같은 시간 위치에 대한 품질을 비교하며, 공간·시간·오디오를 별개로 보존한다.

| 지표 | 측정 | 사용 제약 |
|---|---|---|
| 메타데이터 | width/height, effective fps, pixel format, HDR, video/audio bitrate, encoder tags | 태그 신뢰 제한, 해상도·용량만으로 우위 금지 |
| 디테일/선명도 | laplacian/gradient, 고주파 에너지, edge width | 노이즈, 과도 샤프닝, 게임 UI가 점수 부풀림 가능 |
| 압축 열화 | blockdetect, blurdetect, ringing, banding/CAMBI 후보 | 콘텐츠 종류별 보정 필요 |
| 움직임/시간 | unique frame ratio, duplicated frames, freeze, PTS irregularity | 정적 화면은 정상일 수 있음; 대응 위치와 비교 |
| 색/명암 | clipping, color range, HDR metadata, 색상 변화 | 의도적 색상 변환/워터마크 → REVIEW |
| 참조 품질 | VMAF/SSIM/PSNR [S15, S16] | 신뢰된 동일 시점 참조 필요, 해상도·프레임 정렬 및 조건 일치 |
| 오디오 | 채널·샘플레이트·코덱, dropout, clipping, silence, spectral cutoff, loudness | 큰 음량·높은 bitrate가 곧 고음질이 아님 |
| 무참조 추정 | BRISQUE류/기타 NR 모델 후보 | 방송 도메인 검증 필요; 절대 원본 판별 불가 |

[확인] VMAF는 참조 영상에 대한 품질 평가에 쓰이며 NEG는 인코더 비교에서 enhancement gain 영향을 줄이려는 모드이다 [S15]. 두 미지 영상 중 어떤 것이 원본인지, 업스케일인지, 원본 계보를 단독으로 증명할 수 없다. A를 임의 참조로 설정한 높은 VMAF 점수를 A의 절대 우위로 오인하지 않는다. 동일 쌍의 교차 비교는 차이 정도를 설명할 수 있지만 참조 없는 진짜 화질 순위를 보장하지 못한다.

### 9.2 업스케일 방어

1. 큰 해상도 영상 H를 작은 영상 L의 실효 크기에 정규화해 동일 구간의 디테일을 비교한다. 원래 해상도 및 공통 스케일에서 각각 측정.
2. L→H의 여러 보간 모델과 실제 H의 정렬 잔차, edge spread, 반복 픽셀 구조, 고주파 패턴, 압축 artifacts의 일관성을 분석.
3. UI/텍스트·얼굴·게임 질감 등 다양한 씬에서 실제 고유 세부 정보 증가 여부를 비교. 오버샤프닝/AI 보강은 원본 세부 정보로 단정 금지.
4. upscale_suspected / plausible_native / unknown으로 표시하며 확정 원본 표기는 외부 provenance(사용자 명시 원본 등)가 있을 때만 허용. 의심 또는 반대 증거가 있으면 REVIEW.
5. 낮은 해상도가 더 자연스럽고 artifact가 적을 수 있음. 두 버전의 서로 다른 장단점은 Pareto 비교로 유지.

### 9.3 점수 및 우위

[설계] UI에는 0~100의 참고 지표(영상, 오디오, 완전성, 증거 충분도)와 측정 가능 여부를 각각 표기. 등급은 정답셋으로 정규화한 상대 지표이며 실제 MOS/확률로 표기하지 않는다. 초기에는 통합 점수로 자동 처리하지 않는다. 가중치 조정 시 보고서 버전 변경, 평가 재실행.

- 정렬된 20~60초 이상 여러 구간을 초기 품질 샘플 후보로 사용; 짧은 파일·장면 차이 조정. 후보 수에 따라 예산 적용. 최소·중앙값·하위 quantile과 구간별 반례 표시.
- 품질 우위는 한 파일이 모든 보호 차원에서 no-worse이고 최소 한 차원 우수하며, 차이와 측정 불확실성이 정한 margin을 넘을 때만 제안.
- 영상 우수/오디오 열등, 높은 FPS/낮은 디테일, 화질 우수/고유 내용 부족, 업스케일 의심/판별 불가 → 강제 REVIEW.
- 같은 품질이라도 길이가 더 길다는 사실만으로 우위 아님. 추가 내용이 실제 고유이며 무손실로 포함하는지, 다른 구간이 빠지지 않았는지 검증.

## 10. 신뢰도 및 최적 원본 선정 정책

### 10.1 출력 모델

관계 타입: EXACT_BYTES, FULL_CONTENT_MATCH, CONTAINED, PARTIAL_OVERLAP, EDITED_VARIANT, AUDIO_ONLY, VISUAL_ONLY, DISTINCT_OBSERVED, INCONCLUSIVE. EXACT_BYTES 이외에는 트랙·PTS·구간 증거의 세부 타입을 함께 저장한다.

증거 레벨: E0 미분석 / E1 후보 / E2 한 모달·일부 정렬 / E3 독립 모달 및 다구간 정렬 / E4 후보 범위 정밀 검증 / E5 전체 바이트 동일(처리 직전 재확인). 레벨은 확률이 아니다. E4도 비바이트 동일 파일의 모든 미세 고유 정보를 증명하지 못한다.

별도 점수: visual agreement, audio agreement, temporal consistency, distinctive evidence, known coverage, unknown coverage, track parity, quality confidence. 누락 모달은 미측정이지 100점이 아니다. 임계값은 corpus 기반 교정 전 provisional. 초기 예: PDQ Hamming 후보 ≤30은 실험 시작점이며 안전 threshold가 아니다; 3~10개 이상의 시간적으로 분산된 특징 히트 등은 후보 규칙으로만 사용하고 무조건 합격에 사용하지 않는다.

### 10.2 처리 분류

| 상태 | 의미 | 기본 허용 작업 |
|---|---|---|
| KEEP | 보호/유일/품질 우수/계획 보존 파일 | 유지 |
| EXACT_ELIGIBLE | 별도 파일이 완전 동일 바이트이고 보존 정책 충족 | 드라이런 후 사용자 옵트인 격리 |
| CONTENT_REVIEW | 내용 일치/포함 가능, 비동일 바이트 | 수동 검토·명시 승인 후 격리 후보; 자동 금지 |
| CONFLICT | 고유 구간, 품질/트랙 충돌, 변형 | 유지, 표시 및 검토 |
| UNKNOWN | 미분석/실패/증거 부족 | 유지, 재분석 |
| PROTECTED | 백업, 즐겨찾기, 보존 루트 | 처리 금지 |
| QUARANTINED | 검증 후 격리됨 | 복구 또는 별도 정리 승인 |

MVP 및 기본 최종 정책에서 자동 격리는 EXACT_ELIGIBLE에만 제한한다. 최종 버전의 비바이트 동일 자동 처리는 P2 실험 플래그로만 논의하며, 안전 입증이 부족하면 출시하지 않는다. 고유·Unknown·트랙 차이의 자동 삭제는 어떤 단계에서도 금지. 실제 고유 콘텐츠를 가진 파일은 수동 격리 기본도 차단하고, 프로그램 밖의 별도 의도적 사용자 결정에 맡긴다.

### 10.3 보존 정책 게이트 (순서 중요)

1. 후보 파일과 보존 파일은 최신 버전이며 실제 다른 파일 객체인가? 불명확하면 HOLD.
2. 보호 루트/파일, 백업 최소 개수, 삭제 금지 정책, 활성 녹화, 분석 실패 여부 검증.
3. 직접 바이트 동일 또는 명시 수동 검토용 콘텐츠 증거 확보. 콘텐츠의 영상·오디오·자막·첨부·데이터/메타데이터 보존 범위를 분리 확인. 정확 중복에서도 파일시스템 ADS/동반 파일/백업 역할은 별개.
4. 후보 전 범위 직접 보존, Unknown 없음, 고유 트랙 없음, 보존 대상 우위 또는 동일. 품질 추정 불확실 시 HOLD.
5. 보존 대상 모두 고정·예약 및 재검증. 작업 중 보존 파일에 대한 모든 제거 계획 충돌 금지.
6. 사용자 승인(계획 digest, 만료, 정책 버전, 파일 버전 포함), 실제 파일/보존 대상 fingerprint 검증.
7. Executor는 안전 게이트를 다시 수행. 실패 시 작업 전체 또는 해당 항목 중단; 양쪽 유지.

## 11. AMD GPU 가속, 저장 장치 및 성능

[확인] RX 7600 공식 사양은 H.264, HEVC, AV1 디코딩을 지원한다 [S17]. FFmpeg/AMD 문서는 D3D11VA 및 AMF 상호 운용 경로를 설명한다 [S18]. 실제 코덱 프로파일·비트 심도·픽셀 포맷·드라이버·빌드에 따라 하드웨어 디코딩 성공 여부가 달라질 수 있다.

| 작업 | 1차 실행 | GPU 가능성 및 조건 |
|---|---|---|
| 파일 크기·해시·탐색 | CPU/HDD | GPU 이점 낮음, I/O 지배 |
| 영상 디코드 | 소프트웨어 baseline + D3D11VA | 지원 코덱은 CPU 부하 감소 가능. 랜덤 seek·GPU→CPU 복사가 병목일 수 있음 |
| resize/정규화 | CPU | D3D11/AMF 필터 빌드 가용성 테스트. 작은 프레임만 전송하는 경로 비교 |
| 지문/Hamming | CPU SIMD/PopCount | 데이터량, 배치 크기 기준 GPU 이점 실측; MVP 불필요 |
| 오디오 decode/지문 | CPU | GPU 이점 불명확 |
| VMAF/품질 | CPU | CUDA 전용 경로를 AMD에서 가정하지 않음 |
| AI 임베딩 | OFF | P2 Windows ML/ONNX CPU 및 AMD 지원 EP 검토. DirectML은 유지보수 단계 [S19] |
| 원본 인코딩 | 사용 안 함 | AMF 인코더 도입 불필요 |

### 11.1 스케줄러 초기 프로필 [가정]

- 5600X 6코어/12스레드 환경 기준 워커 2개로 시작, 1~4개 적응형. 같은 물리 HDD는 heavy reader 1개, 서로 다른 HDD는 글로벌 상한 내 병렬. 볼륨 개수와 물리 디스크 개수를 혼동하지 않는다. Storage Spaces/RAID/USB는 매핑 불가 시 보수적 공유 자원 그룹.
- CPU 50~75% 목표(제한은 우선순위·워커/FFmpeg 스레드 수 기반, 정확 사용률 보장은 아님), RAM 앱+워커 soft cap 12GB, hard admission 20GB 초기값. 시스템 여유 메모리 별도. GPU 1~2 디코드 워커/VRAM soft cap 4GB 초기값. 64GB 전체 점유 금지.
- SSD 캐시 soft cap 20GB, 사용자 1~100GB 설정, 부족 시 썸네일/재생 캐시 LRU. 핵심 지문·저널 임의 삭제 금지. SSD 여유 공간 최소 10GB 또는 사용자 기준 설정; 부족하면 파생 캐시 생성 중단.
- HDD 순차 읽기 우선. 동일 파일의 지문·품질 작업을 가능한 함께 배치. 희소 seek 반복/키프레임 재디코딩과 연속 디코딩의 분기점 실측.
- 백그라운드 프로필(낮은 CPU 우선순위, HDD 1개씩), 균형, 고성능, 사용자 설정. 대용량 전사/게임 병행 시 일시정지·속도 제한. 동시 실행 중인 다른 앱을 종료하지 않는다.
- 진행률은 단계별 완료/총량, 파일·바이트·재생시간·남은 후보 수를 따로 사용. ETA는 실측 throughput의 이동평균 및 범위, 초기 불명 표시. 스캔 중 새 파일 추가 시 계획량 변동 표기.

### 11.2 규모 계산 및 벤치마크

[가정 예시, 사용자 실제 영상 구성과 무관] 10,000개×평균 2h = 72,000,000초. 5초 간격이면 약 1,440만 프레임 지문; PDQ 32B+PTS 8B의 raw 최소 576MB(인덱스·행·보조 지문·오디오 제외). 1초 간격이면 최소 2.88GB. SQLite row overhead 및 postings가 수배일 수 있으므로 샤딩·배치 압축·메모리 매핑/디스크 인덱스 실험 필요. 프레임 단위 무제한 객체 적재 금지.

10TB를 총합 150MB/s로 한 번 순차 읽으면 약 18.5시간(십진 단위)의 이론적 하한이다. seek, 디코딩, 여러 번 읽기, 휴지 시간, 손상 재시도, 실제 디스크 속도가 추가된다. 3개 HDD 각각 150MB/s를 얻는다면 이론적 6.2시간이나 동시 450MB/s 보장 없음. 지문 분석 시간은 파일별 재생시간/실측 decode speed로 계산. Whisper 성능을 영상 지문 성능에 대입하지 않는다.

PoC 표: 720p/1080p/4K, H.264/HEVC/AV1/TS, 5분/2h 이상 샘플, CPU vs D3D11VA sparse/deep 각각 3회, cold/warm cache, 1/2/4 worker, 동일/다른 물리 HDD. 기록: wall time, MB/s, 영상 재생시간 대비 배속, sampled frame/s, CPU·GPU Video Decode·RAM·VRAM peak, read bytes, seek 수 추정, 실패/폴백률, 지문 유사도 및 후보 recall. 성능이 낮거나 지문 일관성에 문제가 있으면 CPU fallback 기본.

## 12. 데이터베이스 및 증분 분석

[확인] SQLite WAL은 다수 reader와 writer의 동시성에 유리하지만 writer는 한 번에 하나이며 네트워크 파일시스템에는 부적합하다 [S20]. Online Backup API 제공 [S21]. Windows FILE_ID_INFO는 볼륨·파일 식별에 활용 가능 [S22].

[설계] DB는 로컬 SSD. 외래 키 활성화, 명시적 트랜잭션, single writer queue, WAL checkpoint 제어, busy timeout, 안전 저널은 synchronous=FULL 및 flush 정책. DB 마이그레이션 전 SQLite backup API 사용. 단순 DB 파일 복사로 활성 WAL 백업 금지. 대형 binary는 chunk blob 또는 append-only segment(원자적 manifest) 저장. 기록과 캐시는 분리하여 캐시 재생성 가능.

### 12.1 논리 스키마

| 테이블 | 주요 필드·키 |
|---|---|
| volumes | volume_id PK, volume_guid, serial, physical_group, fs_type, online, last_seen |
| roots | root_id PK, volume_id FK, path, recursive, protected, backup_policy, scan_generation |
| files | file_id PK, volume_id, fs_file_id nullable, link_count, current_version, state; identity index |
| paths | path_id PK, file_id, normalized_path, original_path, root_id, seen_generation, online; unique(volume_id, normalized_path) 파일시스템 대소문자 정책 반영 |
| file_versions | version_id PK, file_id, size, mtime, optional change_id, sample_hash, sha256, fingerprint_schema, created_at, stable_state |
| media_streams | stream_id PK, version_id, type, codec, disposition, language, start_us, end_us, properties_json |
| fingerprints | version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, pts bounds, blob_ref, checksum; unique(version_id, modality, algo, params, chunk) |
| candidate_edges | ordered version_a/b, source flags, retrieval_score, policy_version, index_generation, state |
| match_spans | match_id PK, version_a/b, a_start/end_us, b_start/end_us, offset/scale, confidence flags, evidence_ref, verify_version |
| coverage | version_id, comparison_scope, interval bounds, status, evidence_set_id, policy_version |
| quality | version_id, paired_version nullable, range, metric_version, values_json, uncertainty, evidence_ref |
| review_groups | group_id, generation, status; group_members junction; group not authorization |
| plans | plan_id PK, policy_hash, snapshot_digest, status, created/approved_at, expires_at |
| plan_items | item_id PK, plan_id, candidate_version, action, expected_path/id/hash, reason_code, state |
| plan_dependencies | item_id, keeper_version, coverage proof ref, reserve state |
| jobs | job_id PK, kind, idempotency_key unique, state, priority, attempts, lease_until, checkpoint, error_code, generation |
| operations | op_id PK, item_id, source/dest, expected ID/hash/size, phase, journal_seq, error, timestamps |
| quarantine | quarantine_id, op_id, manifest, source path, dest path, sha256, state, restored path |
| events | seq PK, timestamp UTC, actor, event type, subject, reason_code, before/after, integrity fields |
| settings / migrations | schema version, policy version, resource profile, dependency manifest |

인덱스: size/hash, (file_id,version), jobs(state,priority), match endpoint IDs, coverage start, paths FTS5 검색 후보(한글 substring 필요 시 N-gram/LIKE 성능 확인). 정수 microseconds(64-bit), 바이트 64-bit. 모든 경로 Unicode 원문 보존. 메타데이터나 JSON/로그로 임의 명령 실행 금지.

### 12.2 증분 및 재개

- 기본 파일 ID+볼륨, 크기, 수정 시각, 저비용 sample digest 및 알고리즘 버전으로 캐시 유효성을 확인. rename은 가능한 같은 파일 ID로 재연결. FAT/exFAT 등 ID 한계 시 강한 해시 확인 또는 재분석. 파일 ID 재사용·mtime 위조 가능성을 고려해 처리 직전 재확인.
- 파일이 변경되면 새로운 version row, 기존 증거/계획 stale. 신규 파일은 기존 인덱스에도 검색하고 기존 그룹 재계산. 알고리즘 변경은 해당 단계와 파생 결과만 무효화.
- 스캔 루트가 일시 오프라인이면 missing/deleted로 일괄 확정하지 않음. 완료된 scan generation만 경로 상태 업데이트. watcher/USN은 최적화 옵션이며 누락 대비 주기적 reconciliation.
- 작업 상태: QUEUED → RUNNING → CHECKPOINTED/PAUSED → RUNNING → SUCCEEDED/FAILED/STALE/CANCELED. RUNNING lease 만료 시 체크포인트 유효성 확인 후 재시도. COMMIT 이후 상태/체크포인트를 동시에 반영. idempotent chunk key로 이중 insert 방지.
- 체크포인트: 파일·영상 시간창·fingerprint chunk 단위. 재개 시 필요한 앞쪽 context/overlap 재추출. 미완 chunk discard, 완성 checksum 확인. 취소 시 worker 종료 및 Job Object로 자식 프로세스 정리.
- 지수 백오프는 잠긴 파일/일시 I/O 오류만 제한 횟수. deterministic decode failure·파일 손상은 실패 상태와 근거로 남기며 무한 재시도 금지.

## 13. UI 및 사용자 작업 흐름

### 13.1 주요 화면

| 화면 | 필수 기능 |
|---|---|
| Dashboard | 스캔 루트·온라인 디스크·캐시, 중복 후보/검토/보호/실패, 분석 대상/절약 예상/실제 공간 분리 |
| Sources | 여러 폴더·드라이브, 재귀, 제외, 보호/백업, 물리 I/O 그룹 및 여유 공간 |
| Scan control | Quick/Balanced/Deep, pause/resume/stop, 단계·ETA·CPU/GPU/RAM/I/O·오류, 읽기 전용 표시 |
| Results | 그룹/파일 리스트 가상화, 정렬/검색/필터(길이, 해상도, confidence, relation, conflict, drive, size), 근거 열 |
| Compare | 두 파일 동시 미리보기, 공통 시점 seek, 오프셋/재생 drift, A/B 토글, 확대, audio source 토글, 품질 특성·트랙 표 |
| Timeline | 파일별 원래 시간축, 색상+패턴+범례(일치/고유 관측/Unknown), 대응선, zoom/스크럽, 누락 경계, 다파일 가로 스크롤 |
| Retention plan | 권장 keep/격리 후보, 이유 코드, 보호 의존성, 절약량, 충돌·미확인 명확히 표시 |
| Quarantine | 원래 경로, 이동 위치, checksum, 원본 복구, 충돌 시 다른 이름/위치 선택, 로그 export |
| Settings / Diagnostics | 리소스 제한, 캐시, 정책, 도구 경로/버전, 테스트 도구, 개인정보 없는 기본 로그, JSON/CSV export |

### 13.2 화면 예시 (텍스트 와이어프레임)

```text
[그룹 #0127]  관계: 부분 포함 / 검토 필요   예상 절약: 미확정
파일 A | 03:00:00 | 1080p | H.264 | 6.1GB | 보존
파일 B | 04:00:00 |  720p | H.264 | 4.2GB | 보존
A  00:00 [======== 공통 ========] 03:00
B  00:00 [======== 공통 ========][고유 1h] 04:00
        [ 동기 재생 ]  [ 영상 A/B ]  [ 음성 A/B ]
근거: B의 마지막 1h에 대응 구간 없음. A는 공통 구간 품질 우수 추정.
결정: 둘 다 보존. [다음 그룹] [검토 메모] [정밀 재검증]
```

작업 흐름: 폴더 등록 → 읽기 전용 스캔 → 실패/Unknown 확인 → 후보 그룹 검토 → 정밀 분석 요청 → 보존 계획 생성 → 드라이런 보고서 → 사용자 승인 → 격리 → 복구 테스트 → (최종 버전 별도 승인 정리).

미리보기 PTS와 매칭 map 연결, 오디오 양쪽 동시 재생 기본 금지, UI 60fps 목표보다 안정성 우선, 긴 목록 가상화. 재생 캐시는 파생 데이터이며 원본 수정 금지. 모달·키보드·스크린리더용 텍스트, 색상 외 구분 필수. 잠금·오프라인·재검증 경고는 명시적으로 보여준다.

## 14. 파일 안전·격리·복구

### 14.1 핵심 원칙

동일 볼륨 격리는 공간을 실제로 확보하지 않는다. 다른 볼륨으로 격리하면 원래 볼륨 공간은 확보되지만 전체 저장장치의 파일 데이터 양은 감소하지 않으며 여유 공간 필요. 영구 삭제 또는 독립 백업으로 이전 후 명시적 원본 제거가 실제 전체 공간 절약으로 이어진다. MVP는 격리까지이며 UI에 예상 해제량과 실제 해제량을 구분한다. 휴지통은 볼륨·크기·설정에 따라 사용이 불가능할 수 있어 기본 보호 수단으로 간주하지 않는다.

### 14.2 파일 신원과 보호

- Windows 파일 핸들로 볼륨/파일 ID, 크기, 수정 시각, 링크 수, 속성 확인. hardlink alias는 중복 파일 용량으로 합산하지 않는다. reparse point, junction, symlink 기본 건너뛰고 루트 순환 차단. 승인 루트 탈출 금지.
- 녹화 진행/파일 변경/공유 위반, 경로 변경, 오프라인, source와 keeper 동일 파일 객체, 보존 대상이 다른 제거계획에 포함 → fail closed.
- 처리 직전 source와 keeper 모두 읽기 핸들 및 안전한 공유 모드로 검증; 가능하면 동시 변경/rename/delete 차단, 동일 핸들 기반 rename 등 OS 기능 검토. 충돌 제거가 보장되지 않으면 자동 처리 금지. 크기+mtime만으로 통과 금지. 보호 파일 제거 금지.
- exact 자동 처리: SHA-256 일치 확인 후 엄격 모드 바이트 비교로 확정, 별도 파일 객체 및 백업 정책 확인. 파일시스템 ADS·EFS·ACL·hardlink/압축·희소 파일·sidecar 등 보존 차이는 탐지하고 지원 불명확 시 수동 보존. 데이터 스트림과 메타데이터 범위를 정책으로 명시.

### 14.3 저널 상태 및 실행

SQLite와 파일시스템을 단일 ACID 트랜잭션으로 묶을 수 없으므로 write-ahead operation journal 및 복구 상태 머신을 사용한다. DB/격리 위치의 durable manifest(원본 경로/ID, dest, checksum, 단계, op_id) 작성 후 다음 단계 수행. 전원 장애 시 장치/파일시스템의 flush 보장에는 한계가 있다.

동일 볼륨: PREPARED(저널 durable) → VERIFIED_SOURCE_KEEPERS → RENAME_INTENT → RENAMED(no replace, same volume) → VERIFIED_DEST(identity/sha) → COMMITTED. 동명 dest는 UUID 경로, 덮어쓰기 금지. rename 이후 DB commit 전 장애는 실제 두 경로 조회 및 파일 ID/해시로 판정. 불일치 시 RECOVERY_REQUIRED.

다른 볼륨: PREPARED → VERIFIED_SOURCE_KEEPERS → COPYING(dest .partial, exclusive create) → FLUSHED → DEST_HASH_VERIFIED(SHA-256 재읽기 및 필요한 스트림/메타데이터 검증) → DEST_FINALIZED(no replace) → DEST_RECHECKED → SOURCE_REMOVAL_INTENT → source·keeper 재확인 → SOURCE_REMOVED → COMMITTED. Windows MoveFileEx의 cross-volume 옵션은 copy/delete로 동작하므로 [S23] 단일 함수에 안전을 위임하지 않는다. MVP는 다른 볼륨 복사 및 검증까지만 허용, 원래 경로 제거는 이후 안전 검증·명시 승인 기능. 실패 시 source 유지. 복사 중 cancel은 .partial을 별도 파생 파일로 표시하며 임의 덮어쓰기·삭제 금지.

재시작: source/dest 양쪽 있음 → 둘 다 보존하고 상태 조정, 어느 쪽이든 해시/신원 불일치 → RECOVERY_REQUIRED, dest만 valid → 이동 완료 후보를 저널과 대조, 양쪽 없음 → critical 경보 및 모든 관련 작업 중지. 자동으로 다시 삭제하지 않는다.

### 14.4 복구 및 영구 정리

- restore는 원본 경로 존재 여부 확인. 경로 충돌 시 overwrite 금지, 사용자 다른 위치 선택. source/dest 이동과 동일한 해시·저널 정책 적용. 오프라인 볼륨 복귀 대기.
- 격리 파일은 분석 루트 기본 제외. manifest의 독립 export와 DB backup 제공. 저널만으로 가능한 파일 위치 복구 CLI/문서 제공.
- 영구 삭제: MVP 없음. 최종 버전에서만 사용자가 별도 검토한 격리 파일에 대해 명시적 typed confirmation, 최소 보존 정책, keeper 존재/해시, 복구 가능성 경고, 계획 digest 재확인. 시간 경과만으로 영구 삭제 금지. 고유/Unknown을 자동 삭제하지 않는다. 하드링크 등 실제 디스크 여유 증가 불확실성 표시.
- 백업: 중복 제거는 백업이 아니다. 같은 HDD의 격리는 물리 고장 방지책이 아니며 DB 백업도 원본 영상 백업이 아니다. 사용자 지정 복제본 보호 기본.

## 15. 모듈별 상세 기능 명세

각 모듈은 원칙적으로 독립 유닛 테스트, input/output DTO, 실패 reason, algorithm/policy version을 가져야 한다.

| ID / 모듈 | 입력·출력 | 필수 동작 / 완료 조건 |
|---|---|---|
| M01 Domain | file version, interval, proof, plan | 불변조건 타입/검증, 구간 합집합·정렬, UTC/PTS 분리, 순수 로직 테스트 |
| M02 Scanner | roots → inventory events | Unicode·long path·오프라인·하드링크·순환, 읽기 전용; IN_USE/UNSUPPORTED 상태 |
| M03 Metadata | version → media info | ffprobe JSON, timeout, 트랙별 start/end, 오류 분류; 컨테이너 길이 의심 flag |
| M04 ExactHash | file → sample/full hash | stream 읽기, cancellation, pre/post identity, 같은 크기 후보만 전체 hash 단계, 정확 일치 검증 |
| M05 JobStore | job/chunks → durable state | lease, retry, progress, idempotency, restart, schema migration, DB backup |
| M06 MediaWorker | frame/PCM request → data + PTS | FFmpeg 버전·build probe, bounded pipe, CPU/GPU fallback, Job Object, timeout, path injection 방지 |
| M07 VisualFingerprint | sampled frames → hashes | PDQ adapter, 정규화, low-info flag, PTS 정확성, fixture golden data |
| M08 AudioFingerprint | PCM → signatures | Chromaprint/landmark adapter, 전체 duration/청크, silence, 다트랙 상태 |
| M09 CandidateIndex | signatures → hit lists | versioned index, bounded memory, top-K/overflow, incremental lookup, recall vs brute baseline |
| M10 TemporalMatcher | hits → match hypotheses | offset/scale, piecewise alignment, repeated motifs, monotonic spans, evidence |
| M11 CoverageVerifier | hypotheses → intervals | boundary refinement, gaps, audio/visual checks, unknown propagation, tracks |
| M12 QualityEvaluator | aligned spans → metrics | 비교 조건, artifacts, upscale suspicion, uncertainty, no reference limitation |
| M13 RetentionPlanner | direct proofs + policies → plan | keeper reservation, Pareto, review, no transitive deletion, plan digest |
| M14 SafeExecutor | approved plan → op events | read-only default, identity revalidation, durable journal, no overwrite, no auto purge |
| M15 Recovery | journal + paths → state | interruption reconciliation, restore, conflicts fail closed, audit export |
| M16 UI/CLI | query/events → views/commands | virtualized list, timeline, keyboard, local compare, immutable plan preview, exit codes |
| M17 ResourceManager | device metrics + queue → permits | physical-disk limits, CPU/GPU/VRAM/RAM backpressure, pause/drain |
| M18 Diagnostics | benchmark fixtures → reports | versioned metrics, anonymized optional logs, dependency manifest, regression comparisons |

Reason codes 최소: EXACT_MATCH, CONTENT_MATCH, UNIQUE_VIDEO, UNIQUE_AUDIO, UNKNOWN_GAP, TRACK_MISMATCH, UPSCALE_SUSPECTED, QUALITY_CONFLICT, LOW_INFORMATION, OFFSET_AMBIGUOUS, SOURCE_CHANGED, KEEPER_CHANGED, PROTECTED, OFFLINE, DECODE_ERROR, INDEX_OVERFLOW, INSUFFICIENT_SPACE, DEST_EXISTS, JOURNAL_CONFLICT. UI에 사람이 이해할 수 있는 설명 매핑.

## 16. MVP 및 단계별 개발 로드맵

| Phase | 목표·산출물 | Gate (이전 단계 통과 필수) |
|---|---|---|
| 0 조사/PoC | VDF·Czkawka·Similario·PDQ·Chromaprint 비교, 실제 도구 버전/라이선스 manifest, CPU/GPU bench, ADR | 샘플 정답셋·실행 결과·오프라인/도구 증거, 재사용 결정 |
| 1 기반 | 솔루션·Domain·SQLite·Scanner·JobStore, 읽기 전용 CLI | 스캔 재개·동일 파일 ID·오프라인·원본 해시 불변 |
| 2 정확 중복 | sample/full hash, exact group, protected 정책, 드라이런 | 정확 중복 fixture 100%, 크기 다름/해시 변경/alias 안전 |
| 3 안전 격리 | SafeExecutor same-volume, 복구/저널, 테스트 전용 cross-volume copy | fault injection 전 단계, overwrite 0, 원본 손실 0, keeper lock |
| 4 콘텐츠 후보 | MediaWorker, PDQ/pHash, audio, index, full match proposals | positive/negative 분리 및 recall 보고, E1~E3만 사용 |
| 5 부분 및 품질 | temporal alignment, coverage map, multi-file graph, tracks, quality/upscale | containment/partial/unique/unknown 테스트, conflict hold |
| 6 MVP GUI | sources, progress, result, compare thumbnails, timeline, keep/review, quarantine restore | 파일 처리 승인 경로 E5만 자동, 수동 정책 및 end-to-end |
| 7 Scale beta | 10k~50k DB/지문, multi-HDD, GPU, 24~72h soak, performance regression | 리소스 budget 및 재개·복구·보존 검증 |
| 8 공개 최종 | 동기 비교 플레이어, 다대다 계획, 오프라인 배포, 접근성, 선택 AI, 정리 정책 | 모든 safety gate, SBOM, 라이선스, 설치/복구 문서 |

MVP 최종 범위: 스캔·정확 중복·재인코딩/부분 후보·영상/오디오 지문·구간 시각화·기본 품질 근거·수동 검토·정확 중복 격리/복구·증분/재개. Phase 2의 읽기 전용 도구는 alpha 0, Phase 3은 safety alpha. 최종 버전: 세밀한 다대다, 동기 재생, 고급 품질·업스케일 추정, 고급 인덱스, GPU 최적화, 복수 디스크 대시보드, 선택적 임베딩, 배포/라이선스 자동 점검. 비바이트 자동 처리는 보장된 최종 기능이 아니라 별도 안전 연구.

[가정] 1인+무료 AI 에이전트의 일정은 한도 및 검증량에 크게 의존. 기간을 확정하지 않고 Phase gate로 진행한다. 실제 아카이브를 첫 테스트 대상으로 삼지 않으며 50→200→1,000개 사본/읽기 전용→전체 읽기 전용 순서. 안전 기능은 합성 fixture에서 검증한 후 실제 사본으로 검증.

## 17. 테스트 계획

### 17.1 정답 데이터셋

- 합성/사용 허락된 원본 20~50개로 시작. 정적 방송 UI, 대화, 게임, 음악, 검은 화면, 저조도, 자막/채팅, 카메라 변화, 다양한 fps/코덱. 원본과 생성 변환의 타임맵·트랙·hash를 manifest에 저장.
- 변환: byte-copy, remux, H.264/HEVC/AV1 transcode, 720/1080/4K, 비트레이트, fps 변경, 앞뒤 trim, 내부 삭제, 2~5분할, concatenate, 불연속 timestamp, 녹화 중단, 소리 교체·무음·채널 변화, crop/watermark/mirror, 보간/AI upscale, over-sharpen/noise, corrupt/truncate.
- 어려운 negative: 같은 방송 레이아웃/사람/날짜가 다른 방송, 동일 BGM/오프닝, 같은 화면 다른 음성, 같은 음성 다른 화면, 반복 루프, 저정보 화면. 0.1s~수초 고유 구간 삽입, 동일 평균 화질이나 특정 구간 열화.
- 개인 아카이브 사본 50~200개를 수동 라벨링. 트랙·고유 구간을 별도 기록. 튜닝·검증·고정 holdout 분할은 원본 방송 단위로 하여 같은 원본의 변형이 양쪽에 섞이지 않도록 함.

### 17.2 테스트 매트릭스

| 범주 | 필수 케이스 |
|---|---|
| 단위 | Hamming, interval union/difference, 시간 map, PTS 단위, source/keeper gates, reason codes, score missing flags |
| 통합 | ffprobe/FFmpeg 실제 파일, PCM/PDQ, audio/video offset, multi-track, DB→index→plan, GPU fallback |
| 회귀 | golden fingerprint(버전/환경별), previously false matches, unknown gaps, partial/quality conflicts, schema migration |
| Windows FS | 한글/공백/긴 경로, junction, hardlink, same size different bytes, locked/modified file, ADS, case sensitivity, permissions |
| Fault injection | 복사 중 종료, flush 전후, rename 전후, DB commit 전후, disk full, USB 제거, keeper 변경/누락, dest 충돌, DB/cache corruption |
| 스트레스 | 10k/50k synthetic rows and indexed hashes, 장시간 실제 샘플, 24/72h soak, resume 반복, HDD 1~4개 동시, 낮은 SSD 여유 공간 |
| 보안 | 악성 파일명 인수 주입, 절대경로·UNC·reparse, malformed media, worker resource denial, manifest tamper, schema mismatch |
| UI | 중단/재개, ETA 불명 상태, 키보드, 10k list, 표시용 rounding과 보존 판단 분리, 보호/충돌 경고, restore conflict |
| 배포 | 네트워크 차단·클린 Windows VM, 의존성 누락, 버전 mismatch, 한글 경로 설치, uninstall 시 원본/격리 보존 |

각 테스트의 expected/actual, fixture hash, OS/build, tool versions, policy hash, seed, duration, 실패 로그를 기록. 실패를 skip 처리해 통과로 위장 금지. 실제 원본의 write/move/delete가 테스트에서 발생하지 않도록 temp sandbox root만 쓰기 허용. 테스트가 파일을 지우려 하면 경로 guard로 즉시 실패.

## 18. 오탐/미탐 평가 및 수용 기준

평가 단위는 파일 pair, 시간 구간, 보존 판단 세 가지. 후보 recall과 최종 match precision을 별도 계산한다.

- Pair precision = TP/(TP+FP), recall = TP/(TP+FN). 전체 동일, 포함, partial, transformed, audio-only 등의 종류별 micro/macro 집계. Unknown을 별도 분리하고 ground-truth positive 중 보류는 탐지 recall 계산에서 누락으로도 보고한다.
- Interval IoU = 일치 구간 교집합/합집합, start/end absolute error, duration-weighted precision/recall. 짧은 구간 손실은 길이 평균에 숨기지 말고 unique segment count 단위로도 측정.
- False-safe: 실제로 고유 구간/트랙/보호 속성이 있는 파일이 처리 가능으로 잘못 분류된 수. Keeper dependency 실패 수, restore checksum 실패 수, overwrite 수, source loss 수를 별도 기록.
- 품질: 생성 과정으로 참조가 알려진 쌍에 ranking agreement 및 tie/abstain 비율, upscale detection precision/recall, 고유 트랙 오류, 조건별 분포. 실제 원본 provenance 불명 자료는 강제 정답을 부여하지 않음.

### 18.1 초기 출시 목표(실측 아님)

| 항목 | 목표 / 해석 |
|---|---|
| exact duplicate fixture | 정답셋 precision=recall=100%, 원본 손실·overwrite=0 |
| 재인코딩/full match (지원 변환) | holdout precision ≥99%, recall ≥95% 목표 |
| 부분 중복(30초 이상, 지원 변환) | precision ≥98%, recall ≥90% 목표, interval IoU ≥0.95 중앙값 |
| 구간 경계 | 지원 일반 케이스 median ≤0.5s, p95 ≤2s 목표; 이는 UI/분석 목표이지 자동 삭제 허용오차 아님 |
| 고유 구간/트랙 자동 처리 오류 | 테스트 세트 0건, Unknown 자동 처리 0건 |
| 업스케일 | 1차 holdout false-native를 별도 보고; 초기 ≥95% precision 목표는 분명한 사례만, 모호 사례 abstain. 미달 시 품질 우위 자동화 금지 |
| 재개·복구 | 지정 fault injection 시나리오에서 checksum mismatch/원본 손실/overwrite 0, 모든 op 재조정 가능 |
| 리소스 | 설정 hard admission/budget 준수, 24h alpha/72h beta 크래시 0 목표, 유의한 메모리/핸들 누수 없음 |
| 증분 | 변경 없는 1,000개 fixture 재스캔에서 지문 재생성 0; 변경된 파일만 해당 파생 증거 갱신 |

어떤 유한한 테스트도 실제 오탐 0%를 입증하지 않는다. 예를 들어 독립 negative 3,000개에서 오류 0건이어도 95% 단측 상한은 대략 0.1%(rule of three)이며 방송 데이터는 독립성도 제한된다. 따라서 통계 목표 충족만으로 비바이트 자동 삭제를 활성화하지 않는다. 숫자 미달 시 품질·변형·부분 기능을 REVIEW로 유지하거나 출시 범위를 축소한다. 검증 corpus와 threshold, 코드 버전 고정 후 재평가.

## 19. 라이선스·배포 및 기술 한계

### 19.1 라이선스 사전 검토

| 구성 | 조사 결과 / 처리 방침 |
|---|---|
| 앱 자체 | MIT 후보(공개 시 선택). AGPL/GPL 코드가 직접 들어갈 경우 정책 재검토 |
| VDF | AGPL-3.0 [S1]. 포크/결합·배포 시 해당 의무 검토. 외부 프로세스 분리가 자동 면제라고 단정하지 않음 |
| Czkawka / Similario | 구성별 MIT/GPL 차이 [S2,S3]. 정확한 크레이트별 LICENSE, 전이 의존성 확인 |
| PDQ/vPDQ/TMK | 저장소 BSD [S7], 사용 파일·third-party 별도 확인 |
| Chromaprint | MIT 라이브러리, FFTW3 등 빌드 선택으로 GPL 영향 가능 [S8] |
| audfprint | 소스·라이선스 파일 및 의존성 확인 후 도입 [S9] |
| FFmpeg | 기본 LGPL 계열, GPL/nonfree 옵션·외부 라이브러리에 따라 달라짐 [S12]. 배포 가능 빌드만 번들, license/소스·빌드 옵션·고지 제공 |
| VMAF | BSD+Patent [S15], 실제 통합 FFmpeg 빌드 라이선스 별도 확인 |
| SQLite / FAISS | SQLite public domain [S24], FAISS MIT [S13] |
| Avalonia / libmpv | Avalonia MIT 기본 [S11], 상용 컴포넌트 제외; mpv 기본 GPL, libmpv LGPL 빌드 가능 [S14], 실제 바이너리 확인 |
| 모델/코덱 | 모델 가중치/데이터/런타임 별도 라이선스. 코덱 특허·상표·지역별 배포 문제는 오픈소스 라이선스와 별개 |

릴리스 gate: SBOM(예: SPDX/CycloneDX), THIRD_PARTY_NOTICES, 라이선스 원문, 소스 제공 의무/빌드 정보, 버전·SHA-256 manifest, 오프라인 패키지, CVE/악성 미디어 리스크 업데이트. 코드서명 비용이 필요할 수 있으므로 무료 배포 가능하다고 서명까지 무료라 단정하지 않는다. 미서명 설치 경고 안내. 법률 검토 전 출시 적합성을 보장하지 않는다.

### 19.2 한계와 완화

| 한계 | 대응 |
|---|---|
| sparse sampling으로 짧은 차이 누락 | Deep/경계·내부 검증, Unknown 보존, 비바이트 자동 금지 |
| 정적 방송 및 공통 음원 | 저정보 가중치, 서로 다른 시간 위치·영상/오디오 교차검증, 반복 negative corpus |
| 업스케일/AI 복원 원본 계보 불명 | 참조·provenance 없는 절대 판정 금지, 불확실하면 보존 |
| 장시간 영상 탐색 비용 | 다단계 인덱스, 순차 읽기, adaptive sampling, 증분 |
| 손상/불완전/TS 시간축 | decode diagnostics, 실제 PTS, no destructive action |
| HDD 장애/전원 장애 | 복제본 정책, durable 저널·검증·독립 manifest; 동일 볼륨 격리의 한계 고지 |
| 다중 트랙·오버레이·자막 | 보존 대상으로 별도 검사, 가림 지문은 탐지 전용 |
| ANN top-K/색인 손실 | exact baseline과 recall 검증, Deep mode, overflow 표시 |
| GPU 성능 이점 불확실 | CPU baseline, runtime capability probe, 필요 시 software fallback |
| AI 에이전트의 변경/토큰 한도 | checkpoint, 작은 작업, 독립 검증, 기존 안전 게이트 변경 금지 |

## 20. AI 개발 에이전트 실행 지시서

### 20.1 저장소 구조 (제안)

```text
/docs/PRD.md
/docs/adr/                  # 기술 선택·변경 근거
/docs/specs/                # 모듈별 계약 및 요구사항 매핑
/docs/research/             # Phase 0 출처·라이선스·비교·bench
/docs/STATUS.md             # 현재 작업·다음 작업·blocker
/docs/tasks/                # TASK-xxx 개별 지시서
/docs/checkpoints/          # 완료 증거·commit·정확한 재개 위치
/src/Archive.Domain/
/src/Archive.Application/
/src/Archive.Storage/
/src/Archive.Media/
/src/Archive.Fingerprints/
/src/Archive.Matching/
/src/Archive.Quality/
/src/Archive.Safety/
/src/Archive.Worker/
/src/Archive.Cli/
/src/Archive.Desktop/
/tests/Unit/ /tests/Integration/ /tests/Safety/ /tests/Stress/
/fixtures/manifests/        # 생성 지시·정답·해시, 개인 영상 미커밋
/benchmarks/                # 프로필·재현 절차·결과
/third_party/               # notices, dependency lock manifest
```

### 20.2 작업 분할

| 작업 ID | 선행 | 작업 및 산출물 | 검증 조건 |
|---|---|---|---|
| T000 | 없음 | 문서 저장, 범위/불변조건/위험 register, dependency 후보표 | PRD ID와 요구사항 매핑 |
| T001 | T000 | VDF/Czkawka/Similario 읽기 전용 비교, 라이선스 확인 | 동일 fixture/태그/실측표 |
| T002 | T000 | FFmpeg CPU/D3D11VA, PDQ, Chromaprint CLI/adapter PoC | 도구 hash, output schema, GPU fallback |
| T003 | T001~2 | ADR: 재사용/언어/GUI/인덱스/배포 및 license choice | 근거·대안·실패 시 fallback, 승인 |
| T010 | T003 | Domain, interval, identity, policies | unit fixtures, no file mutation |
| T011 | T010 | SQLite schema, jobs, backup/migrations | kill/resume/idempotency tests |
| T012 | T010~11 | Scanner/roots/physical volume mapping | Unicode/offline/junction/hardlink |
| T020 | T012 | ExactHash & exact candidates | equality, mutation, size collision |
| T021 | T020 | retention policy/dry-run exact | keeper/backup protection, JSON report |
| T030 | T021 | journal/rename/restore same-volume | crash injection every transition |
| T031 | T030 | cross-volume verified copy (no source removal in MVP) | disk full, hash, conflict, restart |
| T040 | T012 | MediaWorker and resource scheduler | bounded pipes, timeout, cancellation |
| T041 | T040 | visual/audio fingerprint providers | PTS/normalization/cached chunks |
| T042 | T041 | candidate indexes | brute-force recall, bounded memory |
| T050 | T042 | temporal alignment/piecewise | trim, split, repeat, drift fixtures |
| T051 | T050 | coverage/track verification | unique/unknown propagation, no chain |
| T052 | T051 | quality metrics/upscale suspicion | known reference ranking, unknown cases |
| T053 | T030,T051~52 | multi-file planner/review | direct proof, conflicts, no cascading removal |
| T060 | T021,T053 | Avalonia UI/progress/results/timeline | read-only default, list virtualization |
| T061 | T030,T060 | quarantine UI/restore, compare preview | approval and end-to-end |
| T070 | T061 | large corpus benchmark/stress | 10k/50k, 24h, resource cap report |
| T071 | T070 | optional fast paths/dense compare/playback | baseline unchanged and measured benefits |
| T080 | T070 | offline release, SBOM, user docs | clean VM, no network, recovery docs |

T040~T053은 분석-only 상태에서 개발 가능하나 실제 비바이트 파일 mutation 권한을 부여하지 않는다. 임베딩 및 cross-volume source removal/purge는 MVP 완료 후 새로운 별도 TASK와 safety ADR이 필요하다.

### 20.3 에이전트 실행 규칙

1. 매 세션 시작 시 PRD, STATUS, 최신 checkpoint, 관련 ADR/모듈 계약, git status/log를 읽는다. 현재 branch 및 미커밋 변경을 확인한다. 사용자 변경을 되돌리거나 전체 구조를 임의 재작성하지 않는다.
2. 한 번에 활성 TASK 하나. 무료 모델 rate limit 고려해 서브에이전트 동시 실행 최대 1개 기본, 메인과 병렬 모델 요청 최소화. HTTP 429는 가능한 Retry-After 및 제한된 지수 백오프; 실패를 완료 처리 금지. 에이전트가 실제로 실행하지 않은 테스트를 통과로 기재하지 않는다.
3. 작업 시작 전 목표/허용 수정 범위/금지 항목/테스트를 TASK에 기록. 가능하면 하나의 모듈·하나의 검증 가능한 기능으로 분리. 계약 변경은 ADR로 기록하고 영향 테스트 추가.
4. 구현 작업 시 작고 독립적인 변경. 안전 모듈/threshold/보존 정책을 작업 편의를 위해 약화 금지. 신규 dependency, network, AGPL/GPL 코드 결합, 원본 변형, 영구 삭제 API는 별도 승인 없이는 추가 금지.
5. lint/build → 관련 단위 테스트 → 통합 테스트 → 안전 회귀 → 변경 diff 검토. 테스트 실행 결과·실패·미실행 이유·fixture/버전·commit 기록. green gate 없으면 다음 Phase 금지.
6. 토큰 부족/세션 중단 예상 시 즉시 STATUS/checkpoint 저장. 미완 파일, 현재 실행 step, 마지막 성공 테스트, 재현 명령, 다음 한 작업, blocker 기록. 다음 세션은 해당 위치부터 이어서 실행. 같은 조사 재수행 최소화.
7. Git은 작은 checkpoint commit. 실사용 방송 데이터, DB 경로·개인 로그·캐시·비밀값·영상 파일은 gitignore. 원본 보호 루트의 경로가 공개되지 않도록 로그 샘플 익명화. 강제 push, reset --hard, 일괄 삭제, 테스트 목적의 실제 원본 경로 사용 금지.
8. 사용자 승인 전에는 Phase 0 조사만 진행. 이후 승인된 TASK 순서대로 진행하며, 명시적 파일 안전 변경과 출시 gate는 사용자 검토가 필요하다.

### 20.4 STATUS 및 체크포인트 템플릿

```text
project_prd_version: 1.0
phase: 0
active_task: T000
state: NOT_STARTED | IN_PROGRESS | BLOCKED | VERIFYING | PASSED
branch / base_commit / checkpoint_commit:
last_completed_task:
changed_files:
contracts_or_ADR_changes:
commands_run_and_exit_codes:
tests_passed / failed / not_run:
fixture_and_dependency_versions:
safety_invariants_verified:
known_risks_or_blockers:
resume_from_exact_step:
next_task:
```

### 20.5 첫 개발 세션에 전달할 지시문

> 첨부 PRD v1.0을 마스터 요구사항으로 사용한다. 현재는 Phase 0 기술 검증만 수행한다. 앱 구현이나 원본 영상 쓰기·이동·삭제를 시작하지 않는다. 기존 VDF, Czkawka/Krokiet, Similario 및 PDQ/Chromaprint의 고정 태그/커밋, 라이선스, CLI/출력 범위를 확인하고 읽기 전용 사본/합성 데이터로 비교하라. FFmpeg CPU와 D3D11VA의 희소·연속 분석 경로를 동일 조건으로 측정하라. 확인된 사실과 미검증 가정을 구분하고, 벤치마크 없이 성능을 보장하지 말라. 결과는 docs/research, ADR, STATUS, checkpoints에 저장하라. TASK를 한 번에 하나만 수행하고 중단 시 이어서 수행할 수 있도록 정확한 상태를 남겨라. Phase 0 gate 충족과 사용자 승인 전에는 후속 구현으로 넘어가지 말라.

## 부록 A. 요구사항 추적표

| 요구사항 | 명세 | 모듈/검증 |
|---|---|---|
| 완전 동일·재인코딩·코덱 차이 | §6~7 | M04,M07~M09; T020,T041~42 |
| 부분·분할·누락·고유 구간 | §8 | M10,M11; T050~51 |
| 음질·화질·업스케일·충돌 | §9~10 | M12,M13; T052~53 |
| 보존 추천/자동 안전/사용자 검토 | §10,14 | M13~15; T021,T030~31,T053 |
| 리소스·다중 HDD·GPU | §11 | M06,M17; T002,T040,T070 |
| DB·캐시·증분·재개 | §12 | M02,M05,M09; T011~12,T042 |
| UI·재생·타임라인·검색 | §13 | M16; T060~61,T071 |
| 드라이런·격리·복구·무결성 | §14 | M14,M15; T030~31 |
| 테스트·오탐/미탐 | §17~18 | M18 및 모든 gate |
| 라이선스·무료 배포 | §19 | T001,T003,T080 |
| AI 작업 상태·체크포인트 | §20 | 모든 TASK |

## 부록 B. 공개 조사 출처 (2026-12-15 열람)

공식 저장소와 공식 문서를 우선 사용했다. 실제 설치/실행, 현재 설치된 드라이버 확인, 모든 소스·전이 의존성 감사 및 영상 데이터셋 실측은 이번 문서 작성 범위에 포함되지 않았다. 개발 시작 시 commit/tag와 조회 시점, 테스트 환경을 별도로 고정해야 한다.

- S1. Video Duplicate Finder: https://github.com/0x90d/videoduplicatefinder ; https://github.com/0x90d/videoduplicatefinder/wiki/How-Duplicate-Detection-Works
- S2. Czkawka: https://github.com/qarmin/czkawka ; https://github.com/qarmin/czkawka/blob/master/instructions/Instruction_Krokiet.md ; https://github.com/qarmin/czkawka/blob/master/instructions/FAQ.md
- S3. Similario: https://github.com/qarmin/similario
- S4. Video simili duplicate cleaner: https://github.com/theophanemayaud/video-simili-duplicate-cleaner
- S5. vid-fp: https://github.com/Danielnara24/vid-fp
- S6. DupFinder: https://github.com/burnersen/DupFinder
- S7. Meta ThreatExchange: https://github.com/meta/ThreatExchange ; https://github.com/meta/ThreatExchange/blob/main/vpdq/README.md ; https://github.com/meta/ThreatExchange/blob/main/tmk/README.md ; https://github.com/meta/ThreatExchange/blob/main/LICENSE
- S8. Chromaprint: https://github.com/acoustid/chromaprint ; https://acoustid.org/chromaprint ; https://github.com/acoustid/chromaprint/blob/master/src/cmd/fpcalc.cpp
- S9. audfprint: https://github.com/dpwe/audfprint ; https://github.com/dpwe/audfprint/blob/master/LICENSE
- S10. .NET support policy: https://dotnet.microsoft.com/en-us/platform/support/policy
- S11. Avalonia: https://github.com/AvaloniaUI/Avalonia ; https://docs.avaloniaui.net/tools/faq
- S12. FFmpeg legal / codecs: https://ffmpeg.org/legal.html ; https://www.ffmpeg.org/ffmpeg-codecs.html
- S13. FAISS binary index / license: https://github.com/facebookresearch/faiss/wiki/Binary-indexes ; https://github.com/facebookresearch/faiss/blob/main/LICENSE
- S14. mpv: https://github.com/mpv-player/mpv ; https://github.com/mpv-player/mpv/blob/master/Copyright
- S15. VMAF: https://github.com/Netflix/vmaf ; https://github.com/Netflix/vmaf/blob/master/resource/doc/models_v0.md ; https://github.com/Netflix/vmaf/blob/master/resource/doc/faq.md
- S16. FFmpeg filters: https://www.ffmpeg.org/ffmpeg-filters.html
- S17. AMD Radeon RX 7600: https://www.amd.com/ko/products/graphics/desktops/radeon/7000-series/amd-radeon-rx-7600.html
- S18. AMD AMF/FFmpeg: https://github.com/GPUOpen-LibrariesAndSDKs/AMF/wiki/FFmpeg-and-AMF-HW-Acceleration
- S19. DirectML: https://github.com/microsoft/DirectML
- S20. SQLite WAL: https://www.sqlite.org/wal.html
- S21. SQLite online backup: https://sqlite.org/backup.html
- S22. Windows FILE_ID_INFO: https://learn.microsoft.com/en-us/windows/desktop/api/winbase/ns-winbase-file_id_info
- S23. Windows MoveFileExW: https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-movefileexw
- S24. SQLite copyright: https://www.sqlite.org/copyright.html

**최종 결정:** 기술적으로 구현 타당성이 있으나 실제 방송 자료에 대한 정확도·처리 시간·최적 스택은 Phase 0에서 검증해야 한다. 처음에는 분석 도구와 안전한 보존 계획을 완성하고, 데이터 제거 자동화는 바이트 동일 및 엄격한 보호 조건에 한정한다. 저장 공간보다 고유 콘텐츠 보존이 상위 목표다.
