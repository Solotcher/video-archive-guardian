using Xunit;

// GA-009/P1-000 — 테스트 병렬화 비활성화:
// P1-000의 전역 잠금 토글(FileMutationGate)과 파일시스템 상태를 다루는 테스트 특성상
// 클래스 간 병렬 실행은 상호 간섭(전역 상태·공유 임시 정리)을 일으킨다. 순차 실행으로 고정한다.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
