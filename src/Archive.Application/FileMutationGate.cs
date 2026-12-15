namespace Archive.Application;

/// <summary>
/// P1-000 — 파일 변경 실행 잠금 게이트. 기본 상태는 **잠김**(읽기 전용 모드).
/// 모든 파일 변경 진입점(SafeExecutor.ExecuteQuarantine, CrossVolumeCopier.CopyToVolume,
/// Recovery.Restore)은 첫 줄에서 RequireAllowed를 호출한다 — 내부 서비스·CLI를 통한 우회도
/// 동일 진입점을 통과하므로 구조적으로 차단된다.
/// 해제 수단은 internal SetUnlocked 뿐이며 InternalsVisibleTo("Unit")로 테스트 어셈블리에서만
/// 접근 가능하다 — Desktop/CLI 어셈블리에서 컴파일 불가이고, 설정 파일·환경변수·CLI 플래그로는
/// 해제할 수 없다(일반 사용자 잠금 해제 금지).
/// </summary>
public static class FileMutationGate
{
    private static bool _unlocked;

    /// <summary>테스트 전용 해제 — internal: 프로덕션 어셈블리에서 호출 불가.</summary>
    internal static void SetUnlocked(bool unlocked) => _unlocked = unlocked;

    /// <summary>파일 변경 진입점 검증 — 잠금 상태(기본)면 fail closed 한다.</summary>
    public static void RequireAllowed(string entryPoint)
    {
        if (!_unlocked)
        {
            throw new InvalidOperationException(
                $"읽기 전용 모드 — 파일 변경 실행은 잠겨 있습니다(P1-000): {entryPoint}. " +
                "원본 영상은 분석 전용이며 격리·이동·복구 실행은 별도 승인 절차 전까지 비활성화됩니다.");
        }
    }
}
