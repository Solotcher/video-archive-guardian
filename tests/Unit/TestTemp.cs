namespace Unit;

/// <summary>
/// GA-009 — 테스트 임시 정리 헬퍼. 클래스 고유 guid 디렉터리와 db 파일만 삭제하고
/// 공유 상위 디렉터리(vag-*)는 절대 재귀 삭제하지 않는다(병렬 테스트 간섭 방지).
/// </summary>
public static class TestTemp
{
    public static void RemoveOwn(params string?[] anyOwnPaths)
    {
        foreach (var p in anyOwnPaths)
        {
            if (string.IsNullOrEmpty(p)) continue;
            var guidDir = OwnDirOf(p);
            if (guidDir is null) continue;
            var prefix = Path.GetDirectoryName(guidDir);
            if (prefix is not null)
            {
                try { foreach (var f in Directory.GetFiles(prefix, "*.db")) File.Delete(f); } catch { }
            }
            try { if (Directory.Exists(guidDir)) Directory.Delete(guidDir, recursive: true); } catch { }
            return;
        }
    }

    /// <summary>경로에서 guid 디렉터리(vag-* 부모 바로 아래)를 찾는다.</summary>
    private static string? OwnDirOf(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = File.Exists(full) ? Path.GetDirectoryName(full) : full;
        while (dir is not null)
        {
            var parent = Path.GetDirectoryName(dir);
            if (parent is null) return null;
            if (Path.GetFileName(parent).StartsWith("vag-", StringComparison.OrdinalIgnoreCase))
            {
                return dir;
            }
            dir = parent;
        }
        return null;
    }
}
