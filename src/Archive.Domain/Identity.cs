namespace Archive.Domain;

/// <summary>파일 버전의 영구 식별자 (PRD §12.1 file_versions.version_id).</summary>
public readonly record struct FileVersionId(Guid Value);

/// <summary>
/// 파일 버전 식별 정보. 경로·파일 ID·크기·mtime·sample_hash 중 하나라도 바뀌면
/// 새 버전으로 취급하며 기존 처리 승인을 무효화한다 (INV-05 데이터 기반).
/// </summary>
public sealed record FileIdentity(
    FileVersionId VersionId,
    long SizeBytes,
    DateTimeOffset ModifiedUtc)
{
    /// <summary>최소 유효성: 크기 0 미만 금지, 빈 식별자 금지.</summary>
    public bool IsValid => SizeBytes >= 0 && VersionId.Value != Guid.Empty;
}
