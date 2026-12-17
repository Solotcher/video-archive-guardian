namespace Archive.Storage;

/// <summary>PRD §12.1 논리 스키마 DDL. 시간은 ISO-8601 UTC 문자열, 구간·바이트는 64비트 정수.</summary>
public static class DatabaseSchema
{
    /// <summary>버전 1 스키마. 문장은 멱등(CREATE TABLE IF NOT EXISTS). GA-003 v2 마이그레이션: plans.destination_root 추가.</summary>
    public static readonly string[] StatementsV1 =
    [
        """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version INTEGER PRIMARY KEY,
            applied_at_utc TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS volumes (
            volume_id TEXT PRIMARY KEY,
            volume_guid TEXT,
            serial TEXT,
            physical_group TEXT,
            fs_type TEXT,
            online INTEGER NOT NULL DEFAULT 1,
            last_seen_utc TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS roots (
            root_id INTEGER PRIMARY KEY,
            volume_id TEXT NOT NULL REFERENCES volumes(volume_id),
            path TEXT NOT NULL,
            recursive INTEGER NOT NULL DEFAULT 1,
            protected INTEGER NOT NULL DEFAULT 0,
            backup_policy TEXT,
            scan_generation INTEGER,
            UNIQUE(volume_id, path)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS files (
            file_id INTEGER PRIMARY KEY,
            volume_id TEXT NOT NULL REFERENCES volumes(volume_id),
            fs_file_id TEXT,
            link_count INTEGER NOT NULL DEFAULT 1,
            current_version TEXT,
            state TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS paths (
            path_id INTEGER PRIMARY KEY,
            file_id INTEGER NOT NULL REFERENCES files(file_id),
            normalized_path TEXT NOT NULL,
            original_path TEXT NOT NULL,
            root_id INTEGER REFERENCES roots(root_id),
            seen_generation INTEGER,
            online INTEGER NOT NULL DEFAULT 1,
            -- PRD §12.1 unique(volume_id, normalized_path): Windows 경로는 볼륨 접두를 포함하므로
            -- normalized_path 단독 unique가 동치다 (paths는 volume_id 컬럼을 갖지 않는다).
            UNIQUE(normalized_path)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS file_versions (
            version_id TEXT PRIMARY KEY,
            file_id INTEGER NOT NULL REFERENCES files(file_id),
            size_bytes INTEGER NOT NULL,
            modified_utc TEXT NOT NULL,
            sample_hash TEXT,
            sha256 TEXT,
            fingerprint_schema TEXT,
            created_at_utc TEXT NOT NULL,
            stable_state TEXT NOT NULL DEFAULT 'unstable'
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS media_streams (
            stream_id INTEGER PRIMARY KEY,
            version_id TEXT NOT NULL REFERENCES file_versions(version_id),
            type TEXT NOT NULL,
            codec TEXT,
            disposition TEXT,
            language TEXT,
            start_us INTEGER,
            end_us INTEGER,
            properties_json TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS fingerprints (
            version_id TEXT NOT NULL REFERENCES file_versions(version_id),
            modality TEXT NOT NULL,
            algorithm TEXT NOT NULL,
            algorithm_version TEXT NOT NULL,
            params_hash TEXT NOT NULL,
            chunk_no INTEGER NOT NULL,
            pts_start_us INTEGER,
            pts_end_us INTEGER,
            blob_ref TEXT,
            checksum TEXT,
            PRIMARY KEY (version_id, modality, algorithm, params_hash, chunk_no)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS candidate_edges (
            edge_id INTEGER PRIMARY KEY,
            version_a TEXT NOT NULL,
            version_b TEXT NOT NULL,
            source_flags TEXT,
            retrieval_score REAL,
            policy_version TEXT,
            index_generation INTEGER,
            state TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS match_spans (
            match_id INTEGER PRIMARY KEY,
            version_a TEXT NOT NULL,
            version_b TEXT NOT NULL,
            a_start_us INTEGER NOT NULL,
            a_end_us INTEGER NOT NULL,
            b_start_us INTEGER NOT NULL,
            b_end_us INTEGER NOT NULL,
            offset_us INTEGER,
            scale REAL,
            confidence_flags TEXT,
            evidence_ref TEXT,
            verify_version TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS coverage (
            coverage_id INTEGER PRIMARY KEY,
            version_id TEXT NOT NULL REFERENCES file_versions(version_id),
            comparison_scope TEXT NOT NULL,
            start_us INTEGER NOT NULL,
            end_us INTEGER NOT NULL,
            status TEXT NOT NULL,
            evidence_set_id TEXT,
            policy_version TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS quality (
            quality_id INTEGER PRIMARY KEY,
            version_id TEXT NOT NULL REFERENCES file_versions(version_id),
            paired_version TEXT,
            range_start_us INTEGER,
            range_end_us INTEGER,
            metric_version TEXT NOT NULL,
            values_json TEXT,
            uncertainty REAL,
            evidence_ref TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS review_groups (
            group_id INTEGER PRIMARY KEY,
            generation INTEGER,
            status TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS review_group_members (
            group_id INTEGER NOT NULL REFERENCES review_groups(group_id),
            version_id TEXT NOT NULL,
            PRIMARY KEY (group_id, version_id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS plans (
            plan_id TEXT PRIMARY KEY,
            policy_hash TEXT NOT NULL,
            snapshot_digest TEXT NOT NULL,
            status TEXT NOT NULL,
            created_at_utc TEXT NOT NULL,
            approved_at_utc TEXT,
            expires_at_utc TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS plan_items (
            item_id INTEGER PRIMARY KEY,
            plan_id TEXT NOT NULL REFERENCES plans(plan_id),
            candidate_version TEXT NOT NULL,
            action TEXT NOT NULL,
            expected_path TEXT,
            expected_id TEXT,
            expected_hash TEXT,
            reason_code TEXT NOT NULL,
            state TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS plan_dependencies (
            dependency_id INTEGER PRIMARY KEY,
            item_id INTEGER NOT NULL REFERENCES plan_items(item_id),
            keeper_version TEXT NOT NULL,
            coverage_proof_ref TEXT,
            reserve_state TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS jobs (
            job_id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            idempotency_key TEXT NOT NULL UNIQUE,
            state TEXT NOT NULL DEFAULT 'QUEUED',
            priority INTEGER NOT NULL DEFAULT 0,
            attempts INTEGER NOT NULL DEFAULT 0,
            lease_until_utc TEXT,
            checkpoint TEXT,
            error_code TEXT,
            generation INTEGER
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS operations (
            op_id TEXT PRIMARY KEY,
            item_id INTEGER REFERENCES plan_items(item_id),
            source_path TEXT,
            dest_path TEXT,
            expected_id TEXT,
            expected_hash TEXT,
            expected_size INTEGER,
            phase TEXT NOT NULL,
            journal_seq INTEGER,
            error TEXT,
            started_utc TEXT,
            finished_utc TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS quarantine (
            quarantine_id TEXT PRIMARY KEY,
            op_id TEXT REFERENCES operations(op_id),
            manifest TEXT NOT NULL,
            source_path TEXT NOT NULL,
            dest_path TEXT NOT NULL,
            sha256 TEXT,
            state TEXT NOT NULL,
            restored_path TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS events (
            seq INTEGER PRIMARY KEY AUTOINCREMENT,
            timestamp_utc TEXT NOT NULL,
            actor TEXT NOT NULL,
            event_type TEXT NOT NULL,
            subject TEXT,
            reason_code TEXT,
            before_json TEXT,
            after_json TEXT,
            integrity TEXT
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS settings (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """,
        // 명시 인덱스 (PRD §12.1)
        "CREATE INDEX IF NOT EXISTS idx_files_volume_fsfile ON files(volume_id, fs_file_id);",
        // N4-01 — paths.file_id 조회(link_count 갱신·경로 대응)를 SEARCH로 전환한다(전체 스캔 제거).
        "CREATE INDEX IF NOT EXISTS idx_paths_file ON paths(file_id);",
        "CREATE INDEX IF NOT EXISTS idx_file_versions_file ON file_versions(file_id);",
        "CREATE INDEX IF NOT EXISTS idx_file_versions_size ON file_versions(size_bytes);",
        "CREATE INDEX IF NOT EXISTS idx_jobs_state_priority ON jobs(state, priority);",
        "CREATE INDEX IF NOT EXISTS idx_match_spans_ab ON match_spans(version_a, version_b);",
        "CREATE INDEX IF NOT EXISTS idx_match_spans_ba ON match_spans(version_b, version_a);",
        "CREATE INDEX IF NOT EXISTS idx_coverage_version_start ON coverage(version_id, start_us);",
        "CREATE INDEX IF NOT EXISTS idx_candidate_edges_ab ON candidate_edges(version_a, version_b);",
    ];
}
