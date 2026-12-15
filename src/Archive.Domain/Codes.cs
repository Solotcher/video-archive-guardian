namespace Archive.Domain;

/// <summary>파일 시간축의 검증 상태 3분할 (PRD §8.2). Unknown은 별도 상태로 유지된다 (INV-01).</summary>
public enum VerifiedStatus
{
    /// <summary>직접 검증된 대응 구간.</summary>
    Verified,

    /// <summary>지정 비교 범위에서 불일치가 검증됨 (전 아카이브 유일성 보장은 아님).</summary>
    UniqueObserved,

    /// <summary>미분석·불명확 — 중복이 아니며, 0초로 반올림 금지 (INV-01).</summary>
    Unknown,
}

/// <summary>처리·실패 사유 코드 (PRD §15 최소 집합). UI 사람 설명 매핑 대상.</summary>
public enum ReasonCode
{
    ExactMatch,
    ContentMatch,
    UniqueVideo,
    UniqueAudio,
    UnknownGap,
    TrackMismatch,
    UpscaleSuspected,
    QualityConflict,
    LowInformation,
    OffsetAmbiguous,
    SourceChanged,
    KeeperChanged,
    Protected,
    Offline,
    DecodeError,
    IndexOverflow,
    InsufficientSpace,
    DestExists,
    JournalConflict,
}
