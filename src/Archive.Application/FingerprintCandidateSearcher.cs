using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// P1-013 Stage 7 — 영상 지문(pHash) 기반 후보 쌍 산출(PRD §7.3).
/// - 현재 버전의 프레임 해시를 CandidateIndex(밴드 LSH, P1-012)에 적재하고 프레임별 조회로 쌍 증거를 집계한다.
/// - 전체 pairwise 금지 원칙 유지: 비교는 밴드 키가 일치한 posting으로 한정된다.
/// - 결과는 candidate_edges에 FINGERPRINT_CANDIDATE로 기록되는 **조사 대상**이며 판정이 아니다 —
///   승격·검증은 Stage 8+(교차 검증·정렬·정밀 분석)에서 수행한다. threshold는 recall 우선의 실험 기본값이다.
/// </summary>
/// <summary>N4-04 잔여 — Search 단계별 경과(계측용, 동작 불변). 마지막 Search 실행 기준.</summary>
public sealed record SearchStageTimings(double LoadMs, double IndexMs, double QueryMs, double EdgeSaveMs);

public sealed class FingerprintCandidateSearcher
{
    public const string EdgeState = "FINGERPRINT_CANDIDATE";

    private readonly Database _db;
    private readonly int _threshold;
    private readonly double _framesPerSecond;
    private readonly int _candidateTopK;

    /// <summary>
    /// candidateTopK 기본값 100 — N4-04 후속 ADR (a)(2026-12-21 — docs/research/N404-lsh-redesign.md §4):
    /// top-K=20이 recall의 지배 한계(잘림 없는 (8,8) recall 42.8% 대비 20.8%·모든 구성 잘림 시 ~21% 수렴)라
    /// top-K=100으로 상한 도달(42.8%)·후보쌍 2배·쿼리 시간 변화 없음. 누락 쌍 Unknown 유지 안전장치는 불변 —
    /// 판정은 Stage 8+ 정밀 검증(후보는 조사 대상).
    /// </summary>
    public FingerprintCandidateSearcher(Database db, int threshold = 24, double framesPerSecond = 1.0, int candidateTopK = 100)
    {
        _db = db;
        _threshold = threshold;
        _framesPerSecond = framesPerSecond;
        _candidateTopK = candidateTopK;
    }

    /// <summary>마지막 Search의 단계별 경과 — 부하 실측(N4-04)용 관측. 동작에는 영향 없다.</summary>
    public SearchStageTimings? LastStageTimings { get; private set; }

    internal (long Overflow, long Truncated) DiskWarnings { get; private set; }

    /// <summary>실험용 B 경로. 제품 Search의 기본 설정과 독립적으로 전체 버전을 조회한다.</summary>
    internal long SearchDisk(int bufferSize = 8192, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DiskWarnings = default;
        using var pairs = new DiskCandidatePairs(_db.Connection.DataSource, bufferSize);
        var frames = LoadCurrentFrameHashes();
        var ids = frames.Keys.Order(StringComparer.Ordinal).ToArray();
        var index = new CandidateIndex(16, 4, 65536);
        var sources = new Dictionary<ulong, List<int>>();
        for (int i = 0; i < ids.Length; i++)
        {
            foreach (var (frame, hash) in frames[ids[i]])
            {
                ct.ThrowIfCancellationRequested();
                index.AddFrame(ids[i], frame, hash);
                if (!sources.TryGetValue(hash, out var owners)) sources[hash] = owners = [];
                if (owners.Count == 0 || owners[^1] != i) owners.Add(i);
            }
        }
        CollectDisk(index, ids, sources, pairs, ct);
        SaveDisk(ids, pairs, ct);
        return pairs.Count;
    }

    internal void CollectDisk(CandidateIndex index, string[] ids, Dictionary<ulong, List<int>> sources,
        DiskCandidatePairs pairs, CancellationToken ct)
    {
        var numbers = ids.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, StringComparer.Ordinal);
        long overflow = 0, truncated = 0;
        foreach (var (hash, owners) in sources)
        {
            ct.ThrowIfCancellationRequested();
            var result = index.FindCandidates(hash, _threshold, ids.Length);
            if (result.OverflowSeen) overflow++;
            if (result.TopKTruncated) truncated++;
            foreach (var hit in result.Hits)
            {
                var target = numbers[hit.VersionId];
                foreach (var owner in owners) pairs.Add(owner, target, hit.MinHamming, ct);
            }
        }
        pairs.Complete(ct);
        DiskWarnings = (overflow, truncated);
    }

    internal void SaveDisk(string[] ids, DiskCandidatePairs pairs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (pairs.Count > int.MaxValue) throw new OverflowException("기존 후보 보고 범위를 초과했습니다.");
        using var tx = _db.Connection.BeginTransaction();
        using var check = _db.Connection.CreateCommand();
        using var insert = _db.Connection.CreateCommand();
        long saved = 0;
        foreach (var (a, b, distance) in pairs.Read(ct))
        {
            if (saved++ % 8192 == 0) DiskCandidatePairs.CheckSpace(_db.Connection.DataSource);
            UpsertEdge(ids[a], ids[b], distance, tx, check, insert);
        }
        ct.ThrowIfCancellationRequested();
        tx.Commit();
    }

    /// <summary>후보 쌍을 산출해 저장하고, 이번 실행에서 발견한 고유 쌍 수를 반환한다.</summary>
    public int Search(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var swLoad = System.Diagnostics.Stopwatch.StartNew();
        var framesByVersion = LoadCurrentFrameHashes();
        swLoad.Stop();
        var swIndex = System.Diagnostics.Stopwatch.StartNew();
        var index = new CandidateIndex();
        foreach (var (versionId, frames) in framesByVersion)
        {
            foreach (var (frameIndex, hash) in frames)
            {
                index.AddFrame(versionId, frameIndex, hash);
            }
        }
        swIndex.Stop();
        var swQuery = System.Diagnostics.Stopwatch.StartNew();

        // 쌍 증거 집계 — 버전 쌍별 최소 해밍과 히트 프레임 수(연속성 재료)
        // N4-04 — postings는 쿼리 단계에서 불변이므로 동일 hash의 FindCandidates 결과는 동일하다.
        // 반복·검정 화면(버전 단위 동일 hash)이 수백만 쿼리를 만들므로 hash별 결과 캐시로
        // 중복 연산을 제거한다(동일 입력·동일 출력 — recall·topK·overflow 판정 불변).
        var queryCache = new Dictionary<ulong, CandidateQueryResult>();
        var evidence = new Dictionary<(string A, string B), (int MinHamming, HashSet<int> Frames)>();
        foreach (var (versionId, frames) in framesByVersion)
        {
            foreach (var (frameIndex, hash) in frames)
            {
                if (!queryCache.TryGetValue(hash, out var result))
                {
                    result = index.FindCandidates(hash, _threshold, _candidateTopK);
                    queryCache[hash] = result;
                }
                foreach (var hit in result.Hits)
                {
                    if (hit.VersionId == versionId)
                    {
                        continue; // 자기 자신 제외
                    }
                    var (a, b) = string.CompareOrdinal(versionId, hit.VersionId) <= 0
                        ? (versionId, hit.VersionId)
                        : (hit.VersionId, versionId);
                    if (!evidence.TryGetValue((a, b), out var current))
                    {
                        evidence[(a, b)] = (hit.MinHamming, [frameIndex]);
                    }
                    else
                    {
                        current.Frames.Add(frameIndex);
                        evidence[(a, b)] = (Math.Min(current.MinHamming, hit.MinHamming), current.Frames);
                    }
                }
            }
        }

        swQuery.Stop();
        var queryMs = swQuery.Elapsed.TotalMilliseconds;
        var swEdge = System.Diagnostics.Stopwatch.StartNew();
        // N4-04 — edge 저장을 단일 트랜잭션으로 묶는다(원자성 향상, 20만 쿼리 자동 커밋 병목 제거).
        // UpsertEdge는 중복 행 없음이 보장되고 재실행 멱등이므로 전체 롤백도 정합이다.
        var saved = 0;
        using (var edgeTx = _db.Connection.BeginTransaction())
        {
            using var checkCmd = _db.Connection.CreateCommand();
            using var insertCmd = _db.Connection.CreateCommand();
            foreach (var ((a, b), pair) in evidence)
            {
                ct.ThrowIfCancellationRequested();
                if (UpsertEdge(a, b, pair.MinHamming, edgeTx, checkCmd, insertCmd))
                {
                    saved++;
                }
            }
            edgeTx.Commit();
        }
        swEdge.Stop();
        LastStageTimings = new SearchStageTimings(
            swLoad.Elapsed.TotalMilliseconds, swIndex.Elapsed.TotalMilliseconds, queryMs, swEdge.Elapsed.TotalMilliseconds);
        return evidence.Count;
    }

    /// <summary>현재 버전의 프레임 해시 적재 — FrameHashStore 공용 적재기 사용.</summary>
    private Dictionary<string, List<(int FrameIndex, ulong Hash)>> LoadCurrentFrameHashes() =>
        FrameHashStore.LoadCurrent(_db, _framesPerSecond);

    /// <summary>후보 edge 저장(중복 방지 — 동일 쌍의 기존 visual-lsh edge는 상태가 바뀌었어도 재생성하지 않는다). 신규 저장 시 true.</summary>
    /// <summary>
    /// 후보 edge 저장(중복 방지 — visual-lsh edge의 상태가 바뀌어도 행은 유지). 신규 저장 시 true.
    /// N4-04 — command를 재사용한다(파싱 제거; 후보 쌍 수십만 건의 반복 저장 병목 실측 대응).
    /// </summary>
    private bool UpsertEdge(string a, string b, int minHamming,
        Microsoft.Data.Sqlite.SqliteTransaction? tx = null,
        Microsoft.Data.Sqlite.SqliteCommand? check = null,
        Microsoft.Data.Sqlite.SqliteCommand? insert = null)
    {
        check ??= _db.Connection.CreateCommand();
        check.Transaction = tx;
        if (check.CommandText.Length == 0)
        {
            check.CommandText = """
                SELECT COUNT(*) FROM candidate_edges
                WHERE version_a = $a AND version_b = $b AND source_flags = 'visual-lsh';
                """;
            check.Parameters.Add("$a", SqliteType.Text);
            check.Parameters.Add("$b", SqliteType.Text);
        }
        check.Parameters["$a"].Value = a;
        check.Parameters["$b"].Value = b;
        if ((long)(check.ExecuteScalar() ?? 0L) > 0)
        {
            return false;
        }
        insert ??= _db.Connection.CreateCommand();
        insert.Transaction = tx;
        if (insert.CommandText.Length == 0)
        {
            insert.CommandText = """
                INSERT INTO candidate_edges(version_a, version_b, source_flags, retrieval_score, state)
                VALUES ($a, $b, 'visual-lsh', $score, $s);
                """;
            insert.Parameters.Add("$a", SqliteType.Text);
            insert.Parameters.Add("$b", SqliteType.Text);
            insert.Parameters.Add("$score", SqliteType.Real);
            insert.Parameters.Add("$s", SqliteType.Text);
        }
        insert.Parameters["$a"].Value = a;
        insert.Parameters["$b"].Value = b;
        insert.Parameters["$score"].Value = (double)minHamming;
        insert.Parameters["$s"].Value = EdgeState;
        return insert.ExecuteNonQuery() > 0;
    }
}
