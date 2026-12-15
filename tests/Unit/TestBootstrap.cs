using System.Runtime.CompilerServices;

namespace Unit;

/// <summary>
/// P1-000 — 테스트 어셈블리 부트스트랩. 안전 모듈 단위 테스트는 테스트 전용 실행 경로에서
/// 진행되므로 어셈블리 로드 시 파일 변경 잠금을 해제한다(테스트 어셈블리 전용 — 프로덕션은 잠김 유지).
/// </summary>
internal static class TestBootstrap
{
    [ModuleInitializer]
    internal static void Init()
    {
        Archive.Application.FileMutationGate.SetUnlocked(true);
    }
}
