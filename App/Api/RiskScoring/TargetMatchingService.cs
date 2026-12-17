using Dapper;
using BlueTrack.Api.Data;

namespace BlueTrack.Api.RiskScoring;

/// <summary>Ignored (D-229): the same row was ignored on Target Match Review before, so it was skipped.</summary>
public enum TargetMatchOutcome { Created, Merged, PendingReview, Ignored }

public sealed record TargetMatchResult(TargetMatchOutcome Outcome, int? TargetKey);

public sealed record TargetMatchIdentifier(string IdentifierType, string IdentifierValue);

/// <summary>
/// Design_Risk-Scoring.md's "Target Matching" section (D-101-105, D-119
/// Phase B) -- the priority-ordered identifier-matching/dedup logic used by
/// both the CSV-upload import path and the internal PendingSafeDerived
/// mechanism (Phase C). The design doc proposed this as a T-SQL stored
/// procedure (usp_MatchOrCreateTarget); implemented here as a C# service
/// instead -- this app had zero existing precedent anywhere for calling a
/// stored procedure from the API layer (confirmed by direct search before
/// building this), while the plain-Dapper-repository pattern used
/// everywhere else in this app already handles everything this logic
/// actually needs (parameterized lookups, a transaction, simple inserts).
/// Same priority-ordered matching, auto-merge, and review-queue behavior
/// either way -- an implementation detail, not a behavior change.
/// </summary>
public sealed class TargetMatchingService(IDbConnectionFactory connectionFactory)
{
    private sealed class CandidateMatch
    {
        public int TargetKey { get; init; }
        public required string IdentifierType { get; init; }
        public required string IdentifierValue { get; init; }
        public int MatchPriority { get; init; }
        public bool RequiresReview { get; init; }
    }

    public async Task<TargetMatchResult> MatchOrCreateAsync(
        int targetTypeKey,
        string targetName,
        int riskScore,
        string? description,
        string? discoverySource,
        IReadOnlyList<TargetMatchIdentifier> identifiers,
        Guid? importBatchId,
        string? sourceFileName,
        int? modifiedByUserKey)
    {
        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        // Step 1: find the best (lowest MatchPriority number = strongest
        // signal) existing match across every identifier this row supplied.
        CandidateMatch? best = null;
        foreach (var identifier in identifiers)
        {
            var match = await connection.QuerySingleOrDefaultAsync<CandidateMatch>("""
                SELECT TOP 1 ti.TargetKey, ti.IdentifierType, ti.IdentifierValue, dt.MatchPriority, dt.RequiresReview
                FROM web.target_identifier ti
                JOIN web.dim_target_identifier_type dt ON dt.IdentifierType = ti.IdentifierType
                WHERE ti.IdentifierType = @IdentifierType AND ti.IdentifierValue = @IdentifierValue
                """, new { identifier.IdentifierType, identifier.IdentifierValue }, transaction);

            if (match is not null && (best is null || match.MatchPriority < best.MatchPriority))
            {
                best = match;
            }
        }

        // Step 2: no match at all -> new Target + every supplied identifier.
        if (best is null)
        {
            var targetKey = await connection.QuerySingleAsync<int>("""
                INSERT INTO web.dim_target (TargetTypeKey, TargetName, RiskScore, Description, DiscoverySource, ImportBatchId, SourceFileName, ModifiedBy, ModifiedDate)
                OUTPUT inserted.TargetKey
                VALUES (@TargetTypeKey, @TargetName, @RiskScore, @Description, @DiscoverySource, @ImportBatchId, @SourceFileName, @ModifiedBy, SYSUTCDATETIME())
                """, new { TargetTypeKey = targetTypeKey, TargetName = targetName, RiskScore = riskScore, Description = description, DiscoverySource = discoverySource, ImportBatchId = importBatchId, SourceFileName = sourceFileName, ModifiedBy = modifiedByUserKey }, transaction);

            foreach (var identifier in identifiers)
            {
                await connection.ExecuteAsync(
                    "INSERT INTO web.target_identifier (TargetKey, IdentifierType, IdentifierValue) VALUES (@TargetKey, @IdentifierType, @IdentifierValue)",
                    new { TargetKey = targetKey, identifier.IdentifierType, identifier.IdentifierValue }, transaction);
            }

            transaction.Commit();
            return new TargetMatchResult(TargetMatchOutcome.Created, targetKey);
        }

        // Step 3: a strong (RequiresReview = 0) match -> auto-merge. Add any
        // identifier values this row supplied that no Target carries yet
        // (an IP address its primary has stays there when the match is a
        // linked target, D-229), and D-316/D-322: take the row's risk score,
        // name, type and (when the row has one) description. Its discovery
        // source stays: it says where the Target was first found.
        if (!best.RequiresReview)
        {
            await AddMissingIdentifiersAsync(connection, transaction, best.TargetKey, identifiers);
            await UpdateFromRowAsync(connection, transaction, best.TargetKey, targetTypeKey, targetName, description, riskScore, modifiedByUserKey);
            transaction.Commit();
            return new TargetMatchResult(TargetMatchOutcome.Merged, best.TargetKey);
        }

        // Step 4: the only match found is weak (e.g. IP-only). D-229: "the
        // same row" is the same discovery source and target name (ignoring
        // case and surrounding spaces) with that identifier.
        var nameKey = targetName.Trim(' ').ToLowerInvariant();
        var sourceKey = (discoverySource ?? "").Trim(' ').ToLowerInvariant();

        // 4a: it was linked before (a linked target from that source with
        // that name), or a review of it was resolved as Link or New Target
        // (that target, even if it has been unlinked since -- never relinked)
        // -> it is that target.
        var knownTargetKey = await connection.QuerySingleOrDefaultAsync<int?>("""
            SELECT TOP (1) TargetKey FROM (
                SELECT lt.TargetKey, CASE WHEN lt.PrimaryTargetKey = @CandidateTargetKey THEN 0 ELSE 1 END AS Rank1, 0 AS Rank2
                FROM web.vw_linked_target lt
                JOIN web.dim_target t ON t.TargetKey = lt.TargetKey
                WHERE LOWER(LTRIM(RTRIM(t.TargetName))) = @NameKey
                  AND LOWER(LTRIM(RTRIM(ISNULL(t.DiscoverySource, N'')))) = @SourceKey
                UNION ALL
                SELECT r.ResolvedTargetKey, 2, r.TargetMatchReviewKey
                FROM web.target_match_review r
                WHERE r.Resolution IN ('Linked', 'NewTarget') AND r.ResolvedTargetKey IS NOT NULL
                  AND r.IdentifierType = @IdentifierType AND r.IdentifierValue = @IdentifierValue
                  AND r.NameMatchKey = @NameKey AND r.SourceMatchKey = @SourceKey
            ) k
            ORDER BY Rank1, Rank2 DESC, TargetKey
            """, new { CandidateTargetKey = best.TargetKey, NameKey = nameKey, SourceKey = sourceKey, best.IdentifierType, best.IdentifierValue }, transaction);
        if (knownTargetKey is { } knownKey)
        {
            await AddMissingIdentifiersAsync(connection, transaction, knownKey, identifiers);
            await UpdateFromRowAsync(connection, transaction, knownKey, targetTypeKey, targetName, description, riskScore, modifiedByUserKey);
            transaction.Commit();
            return new TargetMatchResult(TargetMatchOutcome.Merged, knownKey);
        }

        // 4b: an analyst ignored it before -> skip it.
        var ignored = await connection.QuerySingleOrDefaultAsync<int?>("""
            SELECT TOP (1) 1 FROM web.target_match_review
            WHERE Resolution = 'Ignored' AND IdentifierType = @IdentifierType AND IdentifierValue = @IdentifierValue
              AND NameMatchKey = @NameKey AND SourceMatchKey = @SourceKey
            """, new { NameKey = nameKey, SourceKey = sourceKey, best.IdentifierType, best.IdentifierValue }, transaction);
        if (ignored is not null)
        {
            transaction.Commit();
            return new TargetMatchResult(TargetMatchOutcome.Ignored, null);
        }

        // 4c: queue it for review with the row's own data, unless it is
        // already waiting (UX_target_match_review_Pending enforces one).
        var reviewKey = await connection.QuerySingleOrDefaultAsync<int?>("""
            INSERT INTO web.target_match_review (CandidateTargetKey, IdentifierType, IdentifierValue, ImportBatchId, SourceFileName,
                                                 TargetName, TargetTypeKey, RiskScore, Description, DiscoverySource)
            OUTPUT inserted.TargetMatchReviewKey
            SELECT @CandidateTargetKey, @IdentifierType, @IdentifierValue, @ImportBatchId, @SourceFileName,
                   @TargetName, @TargetTypeKey, @RiskScore, @Description, @DiscoverySource
            WHERE NOT EXISTS (SELECT 1 FROM web.target_match_review WITH (UPDLOCK, HOLDLOCK)
                              WHERE Resolution IS NULL AND IdentifierType = @IdentifierType AND IdentifierValue = @IdentifierValue
                                AND NameMatchKey = @NameKey AND SourceMatchKey = @SourceKey);
            """, new
            {
                CandidateTargetKey = best.TargetKey, best.IdentifierType, best.IdentifierValue, NameKey = nameKey, SourceKey = sourceKey,
                ImportBatchId = importBatchId, SourceFileName = sourceFileName,
                TargetName = targetName.Trim(' '), TargetTypeKey = targetTypeKey, RiskScore = riskScore, Description = description, DiscoverySource = discoverySource
            }, transaction);

        if (reviewKey is { } newReviewKey)
        {
            foreach (var identifier in identifiers.DistinctBy(i => (i.IdentifierType, i.IdentifierValue)))
            {
                await connection.ExecuteAsync(
                    "INSERT INTO web.target_match_review_identifier (TargetMatchReviewKey, IdentifierType, IdentifierValue) VALUES (@Key, @IdentifierType, @IdentifierValue)",
                    new { Key = newReviewKey, identifier.IdentifierType, identifier.IdentifierValue }, transaction);
            }
        }

        transaction.Commit();
        return new TargetMatchResult(TargetMatchOutcome.PendingReview, null);
    }

    /// <summary>
    /// D-316: an import (or the TargetInventory feed) that matches a Target sets its risk score to the row's, so a
    /// re-import updates scores; when it changes, whatever reaches the Target is marked stale for recalculation, as
    /// an edit on the Targets page does. D-322 (the user, 2026-11-04): the row's name and type too, and its
    /// description when it has one (a blank one leaves the Target's). A row that changes nothing writes nothing.
    /// </summary>
    private static async Task UpdateFromRowAsync(System.Data.IDbConnection connection, System.Data.IDbTransaction transaction,
        int targetKey, int targetTypeKey, string targetName, string? description, int riskScore, int? modifiedByUserKey)
    {
        var scoreChanged = await connection.QuerySingleAsync<bool>(
            "SELECT CAST(CASE WHEN RiskScore IS NULL OR RiskScore <> @RiskScore THEN 1 ELSE 0 END AS BIT) FROM web.dim_target WHERE TargetKey = @TargetKey",
            new { TargetKey = targetKey, RiskScore = riskScore }, transaction);
        await connection.ExecuteAsync("""
            UPDATE web.dim_target
            SET RiskScore = @RiskScore, TargetName = @TargetName, TargetTypeKey = @TargetTypeKey,
                Description = COALESCE(@Description, Description), ModifiedBy = @ModifiedBy, ModifiedDate = SYSUTCDATETIME()
            WHERE TargetKey = @TargetKey
              AND (RiskScore IS NULL OR RiskScore <> @RiskScore OR TargetName <> @TargetName OR TargetTypeKey <> @TargetTypeKey
                   OR (@Description IS NOT NULL AND (Description IS NULL OR Description <> @Description)))
            """, new
            {
                TargetKey = targetKey, RiskScore = riskScore, TargetName = targetName.Trim(' '), TargetTypeKey = targetTypeKey,
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(), ModifiedBy = modifiedByUserKey
            }, transaction);
        if (scoreChanged) await RiskScoreStalenessPropagator.MarkEntitiesReachingTargetStaleAsync(connection, transaction, targetKey);
    }

    /// <summary>The identifier types that name one AD object: a Target holding a different value of one is another computer.</summary>
    private static readonly string[] DirectoryObjectIdentifierTypes = ["ADGuid", "ADSid"];

    /// <summary>
    /// D-386: the identifier types that hold a computer's name. A Target derived from a CyberArk address (D-123) holds a
    /// full DNS name as a Hostname, so a name is matched, and counted as held, under either type.
    /// </summary>
    private static readonly string[] NameIdentifierTypes = ["FQDN", "Hostname"];

    /// <summary>
    /// D-386: a computer AD discovery found under a scope. Unlike an import row, it is read again every night, so a match
    /// never overwrites what an analyst or an import set: it only adds the identifiers no Target carries yet, and makes an
    /// 'Other' Target (e.g. one derived from a CyberArk address, D-123) the type AD says it is. A Target whose ADGuid or
    /// ADSid differs from the computer's is a different computer (the same short hostname in two domains), so it isn't
    /// matched. Every identifier supplied is strong (no IP address), so nothing goes to Target Match Review. An FQDN or
    /// Hostname value matches a Target holding it as either type (NameIdentifierTypes).
    /// </summary>
    public async Task<TargetMatchResult> MatchOrCreateFromDirectoryAsync(
        int targetTypeKey,
        int otherTargetTypeKey,
        string targetName,
        int riskScore,
        string? description,
        string discoverySource,
        IReadOnlyList<TargetMatchIdentifier> identifiers)
    {
        if (identifiers.Count == 0) throw new ArgumentException("A computer needs at least one identifier.", nameof(identifiers));

        using var connection = connectionFactory.Create();
        connection.Open();
        using var transaction = connection.BeginTransaction();

        var parameters = new DynamicParameters();
        for (var n = 0; n < identifiers.Count; n++)
        {
            parameters.Add($"T{n}", identifiers[n].IdentifierType);
            parameters.Add($"V{n}", identifiers[n].IdentifierValue);
        }
        var where = string.Join(" OR ", identifiers.Select((identifier, n) => NameIdentifierTypes.Contains(identifier.IdentifierType)
            ? $"(ti.IdentifierType IN ('FQDN', 'Hostname') AND ti.IdentifierValue = @V{n})"
            : $"(ti.IdentifierType = @T{n} AND ti.IdentifierValue = @V{n})"));
        var candidates = (await connection.QueryAsync<CandidateMatch>($"""
            SELECT ti.TargetKey, ti.IdentifierType, ti.IdentifierValue, dt.MatchPriority, dt.RequiresReview
            FROM web.target_identifier ti
            JOIN web.dim_target_identifier_type dt ON dt.IdentifierType = ti.IdentifierType
            WHERE {where}
            """, parameters, transaction)).AsList();

        var own = identifiers.Where(i => DirectoryObjectIdentifierTypes.Contains(i.IdentifierType)).ToList();
        var otherComputers = new HashSet<int>();
        if (own.Count > 0 && candidates.Count > 0)
        {
            var held = await connection.QueryAsync<(int TargetKey, string IdentifierType, string IdentifierValue)>("""
                SELECT TargetKey, IdentifierType, IdentifierValue FROM web.target_identifier
                WHERE TargetKey IN @Keys AND IdentifierType IN @Types
                """, new { Keys = candidates.Select(c => c.TargetKey).Distinct().ToList(), Types = DirectoryObjectIdentifierTypes }, transaction);
            foreach (var h in held)
            {
                var mine = own.FirstOrDefault(i => i.IdentifierType == h.IdentifierType);
                if (mine is not null && !string.Equals(mine.IdentifierValue, h.IdentifierValue, StringComparison.OrdinalIgnoreCase)) otherComputers.Add(h.TargetKey);
            }
        }

        var best = candidates.Where(c => !otherComputers.Contains(c.TargetKey) && !c.RequiresReview)
            .OrderBy(c => c.MatchPriority).ThenBy(c => c.TargetKey).FirstOrDefault();
        if (best is not null)
        {
            await AddMissingDirectoryIdentifiersAsync(connection, transaction, best.TargetKey, identifiers);
            await connection.ExecuteAsync("""
                UPDATE web.dim_target SET TargetTypeKey = @TargetTypeKey, ModifiedDate = SYSUTCDATETIME()
                WHERE TargetKey = @TargetKey AND TargetTypeKey = @OtherTargetTypeKey AND @TargetTypeKey <> @OtherTargetTypeKey
                """, new { best.TargetKey, TargetTypeKey = targetTypeKey, OtherTargetTypeKey = otherTargetTypeKey }, transaction);
            transaction.Commit();
            return new TargetMatchResult(TargetMatchOutcome.Merged, best.TargetKey);
        }

        // A new Target, with the identifiers no other Target carries (another computer's short hostname stays that computer's).
        var targetKey = await connection.QuerySingleAsync<int>("""
            INSERT INTO web.dim_target (TargetTypeKey, TargetName, RiskScore, Description, DiscoverySource, ModifiedDate)
            OUTPUT inserted.TargetKey
            VALUES (@TargetTypeKey, @TargetName, @RiskScore, @Description, @DiscoverySource, SYSUTCDATETIME())
            """, new { TargetTypeKey = targetTypeKey, TargetName = targetName, RiskScore = riskScore, Description = description, DiscoverySource = discoverySource }, transaction);
        await AddMissingDirectoryIdentifiersAsync(connection, transaction, targetKey, identifiers);
        transaction.Commit();
        return new TargetMatchResult(TargetMatchOutcome.Created, targetKey);
    }

    /// <summary>D-386: as AddMissingIdentifiersAsync, except that a name no Target holds as an FQDN or a Hostname is the only kind added.</summary>
    private static async Task AddMissingDirectoryIdentifiersAsync(System.Data.IDbConnection connection, System.Data.IDbTransaction transaction,
        int targetKey, IEnumerable<TargetMatchIdentifier> identifiers)
    {
        foreach (var identifier in identifiers)
        {
            if (!NameIdentifierTypes.Contains(identifier.IdentifierType))
            {
                await AddMissingIdentifiersAsync(connection, transaction, targetKey, [identifier]);
                continue;
            }
            await connection.ExecuteAsync("""
                IF NOT EXISTS (SELECT 1 FROM web.target_identifier WHERE IdentifierType IN ('FQDN', 'Hostname') AND IdentifierValue = @IdentifierValue)
                    INSERT INTO web.target_identifier (TargetKey, IdentifierType, IdentifierValue) VALUES (@TargetKey, @IdentifierType, @IdentifierValue)
                """, new { TargetKey = targetKey, identifier.IdentifierType, identifier.IdentifierValue }, transaction);
        }
    }

    /// <summary>Gives <paramref name="targetKey"/> every identifier in <paramref name="identifiers"/> that no Target carries yet.</summary>
    internal static async Task AddMissingIdentifiersAsync(System.Data.IDbConnection connection, System.Data.IDbTransaction transaction,
        int targetKey, IEnumerable<TargetMatchIdentifier> identifiers)
    {
        foreach (var identifier in identifiers)
        {
            await connection.ExecuteAsync("""
                IF NOT EXISTS (SELECT 1 FROM web.target_identifier WHERE IdentifierType = @IdentifierType AND IdentifierValue = @IdentifierValue)
                    INSERT INTO web.target_identifier (TargetKey, IdentifierType, IdentifierValue) VALUES (@TargetKey, @IdentifierType, @IdentifierValue)
                """, new { TargetKey = targetKey, identifier.IdentifierType, identifier.IdentifierValue }, transaction);
        }
    }
}
