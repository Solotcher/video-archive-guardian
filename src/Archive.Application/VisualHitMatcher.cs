namespace Archive.Application;

/// <summary>프레임 해시 근사 매칭 공용기 — Stage 9(정렬)·Stage 10(커버리지)이 동일 히트를 사용한다.</summary>
internal static class VisualHitMatcher
{
    /// <summary>해밍 ≤ threshold 프레임 쌍을 TemporalHit으로 변환(프레임 index × 1/fps → µs).</summary>
    public static List<TemporalHit> BuildHits(
        List<(int FrameIndex, ulong Hash)> framesA,
        List<(int FrameIndex, ulong Hash)> framesB,
        int threshold,
        double framesPerSecond)
    {
        var hits = new List<TemporalHit>();
        foreach (var (indexA, hashA) in framesA)
        {
            foreach (var (indexB, hashB) in framesB)
            {
                var hamming = VisualFingerprinter.Hamming(hashA, hashB);
                if (hamming <= threshold)
                {
                    hits.Add(new TemporalHit(ToUs(indexA, framesPerSecond), ToUs(indexB, framesPerSecond), hamming));
                }
            }
        }
        return hits;
    }

    private static long ToUs(int frameIndex, double fps) => (long)Math.Round(frameIndex * 1_000_000 / fps);
}
