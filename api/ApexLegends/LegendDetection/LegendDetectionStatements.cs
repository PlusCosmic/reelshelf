using Dapper;
using Npgsql;
using Reelshelf.Video;

namespace Reelshelf.ApexLegends.LegendDetection;

public class LegendDetectionStatements(NpgsqlConnection connection)
{
    public const string AutoTrigger = "auto";
    public const string ManualTrigger = "manual";
    public const string EscalationTrigger = "escalation";

    /// <summary>A run that belongs to an eval: scored against the baseline and never used as a clip's legend.</summary>
    public const string EvalTrigger = "eval";

    private const string RunColumns = """
        id, clip_id, trigger, provider, model, reasoning_effort, prompt_version, status, attempts, frame_count, hud_detected,
        player_legend, player_legend_confidence, player_name, player_name_confidence, teammates::text AS teammates,
        apex_map, apex_map_confidence, apex_mode, apex_mode_confidence,
        raw_response, input_tokens, cached_input_tokens, cache_write_input_tokens, output_tokens, cost_usd,
        duration_ms, error, eval_id, created_at, started_at, completed_at
        """;

    /// <summary>Queues a clip's automatic run. Returns false when the clip already has an unarchived one.</summary>
    public async Task<bool> QueueAutoRunAsync(Guid clipId, string provider, string model, string? reasoningEffort)
    {
        const string sql = """
            INSERT INTO legend_detection_run (clip_id, trigger, provider, model, reasoning_effort)
            VALUES (@ClipId, 'auto', @Provider, @Model, @ReasoningEffort)
            ON CONFLICT (clip_id) WHERE trigger = 'auto' AND archived_at IS NULL DO NOTHING
            """;
        return await connection.ExecuteAsync(sql, new
        {
            ClipId = clipId, Provider = provider, Model = model, ReasoningEffort = reasoningEffort
        }) > 0;
    }

    /// <summary>
    /// Queues an automatic run for each of these clips that is in the category, ready to play, out of the bin and
    /// without an unarchived automatic run; returns how many it queued. A clip still encoding is left to the
    /// automatic run its encode queues.
    /// </summary>
    public async Task<int> QueueAutoRunsForClipsAsync(
        IReadOnlyCollection<Guid> clipIds,
        Guid gameCategoryId,
        string provider,
        string model,
        string? reasoningEffort)
    {
        const string sql = """
            INSERT INTO legend_detection_run (clip_id, trigger, provider, model, reasoning_effort)
            SELECT id, 'auto', @Provider, @Model, @ReasoningEffort
            FROM clip
            WHERE id = ANY(@ClipIds)
              AND game_category_id = @GameCategoryId
              AND video_state = 'ready'
              AND binned_at IS NULL
            ON CONFLICT (clip_id) WHERE trigger = 'auto' AND archived_at IS NULL DO NOTHING
            """;
        return await connection.ExecuteAsync(sql, new
        {
            ClipIds = clipIds.ToArray(),
            GameCategoryId = gameCategoryId,
            Provider = provider,
            Model = model,
            ReasoningEffort = reasoningEffort
        });
    }

    /// <summary>Queues an automatic run for every clip in the category without an unarchived one.</summary>
    public async Task<int> QueueAutoRunsForCategoryAsync(
        Guid gameCategoryId,
        string provider,
        string model,
        string? reasoningEffort)
    {
        const string sql = """
            INSERT INTO legend_detection_run (clip_id, trigger, provider, model, reasoning_effort)
            SELECT id, 'auto', @Provider, @Model, @ReasoningEffort
            FROM clip
            WHERE game_category_id = @GameCategoryId
            ON CONFLICT (clip_id) WHERE trigger = 'auto' AND archived_at IS NULL DO NOTHING
            """;
        return await connection.ExecuteAsync(sql, new
        {
            GameCategoryId = gameCategoryId, Provider = provider, Model = model, ReasoningEffort = reasoningEffort
        });
    }

    public async Task<LegendDetectionRunRow> QueueManualRunAsync(
        Guid clipId,
        string provider,
        string model,
        string? reasoningEffort)
    {
        string sql = $"""
            INSERT INTO legend_detection_run (clip_id, trigger, provider, model, reasoning_effort)
            VALUES (@ClipId, 'manual', @Provider, @Model, @ReasoningEffort)
            RETURNING {RunColumns}
            """;
        return await connection.QuerySingleAsync<LegendDetectionRunRow>(sql, new
        {
            ClipId = clipId, Provider = provider, Model = model, ReasoningEffort = reasoningEffort
        });
    }

    /// <summary>
    /// Creates an eval and queues one of its runs for every labelled clip. Returns the eval's id and how many runs
    /// were queued; no eval is created when no clip is labelled.
    /// </summary>
    public async Task<(Guid? EvalId, int Queued)> CreateEvalAsync(
        string provider,
        string model,
        string? reasoningEffort,
        Guid? createdBy)
    {
        // Dapper opens the connection for each query on its own, but a transaction needs it open throughout.
        bool openedConnection = false;
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
            openedConnection = true;
        }

        try
        {
            return await CreateEvalInTransactionAsync(provider, model, reasoningEffort, createdBy);
        }
        finally
        {
            if (openedConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    private async Task<(Guid? EvalId, int Queued)> CreateEvalInTransactionAsync(
        string provider,
        string model,
        string? reasoningEffort,
        Guid? createdBy)
    {
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        int labelled = await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM legend_detection_label", transaction: transaction);
        if (labelled == 0)
        {
            return (null, 0);
        }

        Guid evalId = await connection.ExecuteScalarAsync<Guid>("""
            INSERT INTO legend_eval (provider, model, reasoning_effort, created_by)
            VALUES (@Provider, @Model, @ReasoningEffort, @CreatedBy)
            RETURNING id
            """, new { Provider = provider, Model = model, ReasoningEffort = reasoningEffort, CreatedBy = createdBy },
            transaction);
        int queued = await connection.ExecuteAsync("""
            INSERT INTO legend_detection_run (clip_id, trigger, provider, model, reasoning_effort, eval_id)
            SELECT clip_id, 'eval', @Provider, @Model, @ReasoningEffort, @EvalId
            FROM legend_detection_label
            """, new { Provider = provider, Model = model, ReasoningEffort = reasoningEffort, EvalId = evalId },
            transaction);
        await transaction.CommitAsync();
        return (evalId, queued);
    }

    /// <summary>Deletes an eval and its runs, including any still queued. Returns false when there was no such eval.</summary>
    public async Task<bool> DeleteEvalAsync(Guid evalId)
    {
        return await connection.ExecuteAsync("DELETE FROM legend_eval WHERE id = @EvalId", new { EvalId = evalId }) > 0;
    }

    /// <summary>
    /// Queues a stronger model's run for a clip whose automatic run was unsure; see
    /// <see cref="LegendDetectionOptions.EscalationModel"/>.
    /// </summary>
    public async Task QueueEscalationRunAsync(Guid clipId, string provider, string model, string? reasoningEffort)
    {
        const string sql = """
            INSERT INTO legend_detection_run (clip_id, trigger, provider, model, reasoning_effort)
            VALUES (@ClipId, 'escalation', @Provider, @Model, @ReasoningEffort)
            """;
        await connection.ExecuteAsync(sql, new
        {
            ClipId = clipId, Provider = provider, Model = model, ReasoningEffort = reasoningEffort
        });
    }

    /// <summary>
    /// Claims the next pending run, or a running one whose worker stopped before finishing, and counts the
    /// attempt. Manual and escalation runs go before automatic ones, so they never wait behind a backfill, and
    /// eval runs go last, so an eval never holds up a new clip; otherwise the oldest goes first. A run that already
    /// failed an attempt waits <paramref name="retryAfter"/> before it is retried. Runs that would be claimable but
    /// have used <paramref name="maxAttempts"/> are failed first and never claimed. Each claim gets a fresh
    /// <c>claim_id</c>, which the processor passes back to <see cref="CompleteRunAsync"/> and
    /// <see cref="FailRunAsync"/>, so only the latest claim's result is written. SKIP LOCKED keeps two API instances
    /// from claiming the same run.
    /// </summary>
    public async Task<ClaimedRunRow?> ClaimNextRunAsync(TimeSpan retryAfter, TimeSpan staleAfter, int maxAttempts)
    {
        const string giveUpSql = """
            UPDATE legend_detection_run
            SET status = 'failed', error = 'Gave up after ' || @MaxAttempts || ' attempts', claim_id = NULL,
                completed_at = now()
            WHERE id IN (
                SELECT id FROM legend_detection_run
                WHERE archived_at IS NULL AND attempts >= @MaxAttempts
                  AND ((status = 'pending' AND (started_at IS NULL OR started_at < now() - @RetryAfter))
                    OR (status = 'running' AND started_at < now() - @StaleAfter))
                FOR UPDATE SKIP LOCKED)
            """;
        object parameters = new { RetryAfter = retryAfter, StaleAfter = staleAfter, MaxAttempts = maxAttempts };
        await connection.ExecuteAsync(giveUpSql, parameters);

        string sql = $"""
            UPDATE legend_detection_run run
            SET status = 'running', attempts = run.attempts + 1, started_at = now(), claim_id = gen_random_uuid()
            FROM clip
            WHERE clip.id = run.clip_id
              AND run.id = (
                  SELECT id FROM legend_detection_run
                  WHERE archived_at IS NULL AND attempts < @MaxAttempts
                    AND ((status = 'pending' AND (started_at IS NULL OR started_at < now() - @RetryAfter))
                      OR (status = 'running' AND started_at < now() - @StaleAfter))
                  ORDER BY trigger = 'eval', trigger = 'auto', created_at
                  LIMIT 1
                  FOR UPDATE SKIP LOCKED)
            RETURNING run.id, run.claim_id, run.clip_id, clip.video_id, clip.video_host, clip.video_version, clip.video_codecs, clip.video_height,
                      clip.video_state, {ClipVideoColumns.ThumbnailsReadySql("clip")},
                      run.trigger, run.provider, run.model, run.reasoning_effort, run.attempts
            """;
        return await connection.QuerySingleOrDefaultAsync<ClaimedRunRow>(sql, parameters);
    }

    /// <summary>
    /// Records a claim's result. Nothing is written unless the run is still running under
    /// <paramref name="claimId"/>: a run reclaimed after its processor went quiet, or already finished, keeps what it
    /// has. Returns whether the result was written, and whether the run had been archived meanwhile ("Start fresh").
    /// </summary>
    public async Task<(bool Written, bool Archived)> CompleteRunAsync(
        Guid runId,
        Guid claimId,
        string promptVersion,
        int frameCount,
        LegendRecognition recognition,
        int durationMs)
    {
        const string sql = """
            UPDATE legend_detection_run
            SET status = 'succeeded',
                prompt_version = @PromptVersion,
                frame_count = @FrameCount,
                hud_detected = @HudDetected,
                player_legend = @PlayerLegend,
                player_legend_confidence = @PlayerLegendConfidence,
                player_name = @PlayerName,
                player_name_confidence = @PlayerNameConfidence,
                teammates = @Teammates::jsonb,
                apex_map = @ApexMap,
                apex_map_confidence = @ApexMapConfidence,
                apex_mode = @ApexMode,
                apex_mode_confidence = @ApexModeConfidence,
                raw_response = @RawResponse,
                input_tokens = @InputTokens,
                cached_input_tokens = @CachedInputTokens,
                cache_write_input_tokens = @CacheWriteInputTokens,
                output_tokens = @OutputTokens,
                cost_usd = @CostUsd,
                duration_ms = @DurationMs,
                error = NULL,
                completed_at = now()
            WHERE id = @RunId AND claim_id = @ClaimId AND status = 'running'
            RETURNING archived_at IS NOT NULL
            """;
        LegendDetectionResult result = recognition.Result;
        bool? archived = await connection.QuerySingleOrDefaultAsync<bool?>(sql, new
        {
            RunId = runId,
            ClaimId = claimId,
            PromptVersion = promptVersion,
            FrameCount = frameCount,
            result.HudDetected,
            PlayerLegend = result.Player.Legend,
            PlayerLegendConfidence = (float)result.Player.LegendConfidence,
            PlayerName = result.Player.Name,
            PlayerNameConfidence = (float?)result.Player.NameConfidence,
            Teammates = result.TeammatesJson(),
            result.ApexMap,
            ApexMapConfidence = (float?)result.ApexMapConfidence,
            result.ApexMode,
            ApexModeConfidence = (float?)result.ApexModeConfidence,
            recognition.RawResponse,
            InputTokens = (int?)recognition.InputTokens,
            CachedInputTokens = (int?)recognition.CachedInputTokens,
            OutputTokens = (int?)recognition.OutputTokens,
            CacheWriteInputTokens = (int?)recognition.CacheWriteInputTokens,
            recognition.CostUsd,
            DurationMs = durationMs
        });
        return (archived is not null, archived == true);
    }

    /// <summary>
    /// Records a claim's failed attempt; the run goes back to pending unless <paramref name="retry"/> is false or it
    /// has been archived, since an archived pending run is never claimed again. Like
    /// <see cref="CompleteRunAsync"/>, nothing is written unless the run is still running under
    /// <paramref name="claimId"/>; returns whether it was.
    /// </summary>
    public async Task<bool> FailRunAsync(
        Guid runId,
        Guid claimId,
        string error,
        string? promptVersion,
        string? rawResponse,
        bool retry)
    {
        const string sql = """
            UPDATE legend_detection_run
            SET status = CASE WHEN @Retry AND archived_at IS NULL THEN 'pending' ELSE 'failed' END,
                error = @Error,
                prompt_version = COALESCE(@PromptVersion, prompt_version),
                raw_response = COALESCE(@RawResponse, raw_response),
                completed_at = CASE WHEN @Retry AND archived_at IS NULL THEN NULL ELSE now() END
            WHERE id = @RunId AND claim_id = @ClaimId AND status = 'running'
            """;
        return await connection.ExecuteAsync(sql, new
        {
            RunId = runId,
            ClaimId = claimId,
            Error = error,
            PromptVersion = promptVersion,
            RawResponse = rawResponse,
            Retry = retry
        }) > 0;
    }

    /// <summary>
    /// Archives every unarchived run, including queued ones, which will then never be processed. Eval runs are left
    /// alone: an eval is removed by deleting it.
    /// </summary>
    public async Task<int> ArchiveAllRunsAsync()
    {
        const string sql = """
            UPDATE legend_detection_run SET archived_at = now()
            WHERE archived_at IS NULL AND trigger <> 'eval'
            """;
        return await connection.ExecuteAsync(sql);
    }

    public async Task<List<LegendDetectionRunRow>> GetRunsForClipAsync(Guid clipId)
    {
        string sql = $"""
            SELECT {RunColumns}
            FROM legend_detection_run
            WHERE clip_id = @ClipId AND archived_at IS NULL
            ORDER BY created_at DESC
            """;
        return (await connection.QueryAsync<LegendDetectionRunRow>(sql, new { ClipId = clipId })).ToList();
    }

    /// <summary>Every owner's clips in the category, since a backfill runs against all of them.</summary>
    public async Task<List<ReviewClipRow>> GetClipsForReviewAsync(Guid gameCategoryId)
    {
        string sql = $"""
            SELECT clip.id, clip.video_id, clip.video_host, clip.video_version, clip.video_codecs, clip.video_height,
                   clip.video_state, {ClipVideoColumns.ThumbnailsReadySql("clip")},
                   clip.title, clip.length, clip.created_at,
                   COALESCE(owner.global_name, owner.username) AS owner_name
            FROM clip
            JOIN app_user owner ON owner.id = clip.owner_id
            WHERE clip.game_category_id = @GameCategoryId
            ORDER BY clip.created_at DESC
            """;
        return (await connection.QueryAsync<ReviewClipRow>(sql, new { GameCategoryId = gameCategoryId })).ToList();
    }

    /// <summary>
    /// The most recent run for each clip, with how many runs the clip has had in total. Eval runs are left out, so
    /// the review list shows what production did.
    /// </summary>
    public async Task<List<LatestRunRow>> GetLatestRunsAsync(List<Guid> clipIds)
    {
        if (clipIds.Count == 0)
        {
            return [];
        }

        string sql = $"""
            SELECT DISTINCT ON (clip_id) {RunColumns}, COUNT(*) OVER (PARTITION BY clip_id) AS run_count
            FROM legend_detection_run
            WHERE clip_id = ANY(@ClipIds) AND archived_at IS NULL AND trigger <> 'eval'
            ORDER BY clip_id, created_at DESC
            """;
        return (await connection.QueryAsync<LatestRunRow>(sql, new { ClipIds = clipIds })).ToList();
    }

    /// <summary>
    /// Run counts, token totals and accuracy per provider, model, reasoning effort and prompt version, with each archived batch
    /// kept apart from the current runs. Current runs come first; archived groups that never ran are left out.
    /// Accuracy covers succeeded runs on labelled clips: the owner's legend must match exactly, and teammates as
    /// an unordered set, scored only for runs whose prompt asked for teammates (their <c>teammates</c> is not
    /// null). A confident mistake is any wrong legend reported at <paramref name="confidentAt"/> or above.
    /// </summary>
    public async Task<List<UsageRow>> GetUsageAsync(double confidentAt)
    {
        const string sql = """
            WITH scored AS (
                SELECT run.*,
                       -- A run has no prompt version until it reaches the model, so queued runs and runs that
                       -- failed before then count towards their batch's latest version instead of a row of their own.
                       COALESCE(run.prompt_version, FIRST_VALUE(run.prompt_version) OVER (
                           PARTITION BY run.provider, run.model, run.reasoning_effort, run.archived_at
                           ORDER BY run.prompt_version IS NULL, run.created_at DESC)) AS batch_prompt_version,
                       run.status = 'succeeded' AND label.legend_labelled_at IS NOT NULL AS labelled,
                       run.player_legend IS NOT DISTINCT FROM label.player_legend AS player_correct,
                       ARRAY(SELECT teammate ->> 'legend'
                             FROM jsonb_array_elements(COALESCE(run.teammates, '[]'::jsonb)) teammate
                             WHERE teammate ->> 'legend' IS NOT NULL
                             ORDER BY 1)
                           = ARRAY(SELECT legend FROM unnest(label.teammate_legends) legend ORDER BY 1)
                           AS teammates_correct,
                       (run.player_legend IS DISTINCT FROM label.player_legend
                            AND run.player_legend IS NOT NULL
                            AND run.player_legend_confidence >= @ConfidentAt)
                           OR EXISTS (
                               SELECT 1
                               FROM jsonb_array_elements(COALESCE(run.teammates, '[]'::jsonb)) teammate
                               WHERE teammate ->> 'legend' IS NOT NULL
                                 AND (teammate ->> 'legend_confidence')::float8 >= @ConfidentAt
                                 AND NOT (teammate ->> 'legend' = ANY(label.teammate_legends)))
                           AS confident_mistake,
                       run.status = 'succeeded' AND run.apex_map IS NOT NULL AND label.apex_map_labelled_at IS NOT NULL AS map_labelled,
                       run.apex_map IS NOT DISTINCT FROM label.apex_map AS map_correct,
                       run.status = 'succeeded' AND run.apex_mode IS NOT NULL AND label.apex_mode_labelled_at IS NOT NULL AS mode_labelled,
                       run.apex_mode IS NOT DISTINCT FROM label.apex_mode AS mode_correct
                FROM legend_detection_run run
                LEFT JOIN legend_detection_label label ON label.clip_id = run.clip_id
            )
            SELECT provider,
                   model,
                   reasoning_effort,
                   batch_prompt_version AS prompt_version,
                   COUNT(*) FILTER (WHERE status = 'succeeded') AS succeeded,
                   COUNT(*) FILTER (WHERE status = 'failed') AS failed,
                   COUNT(*) FILTER (WHERE status IN ('pending', 'running') AND archived_at IS NULL) AS queued,
                   COALESCE(SUM(input_tokens), 0) AS input_tokens,
                   COALESCE(SUM(cached_input_tokens), 0) AS cached_input_tokens,
                   COALESCE(SUM(output_tokens), 0) AS output_tokens,
                   AVG(duration_ms)::int AS average_duration_ms,
                   COUNT(*) FILTER (WHERE labelled) AS labelled,
                   COUNT(*) FILTER (WHERE labelled AND player_correct) AS player_correct,
                   COUNT(*) FILTER (WHERE labelled AND teammates IS NOT NULL) AS squad_labelled,
                   COUNT(*) FILTER (WHERE labelled AND teammates IS NOT NULL AND teammates_correct) AS teammates_correct,
                   COUNT(*) FILTER (WHERE labelled AND confident_mistake) AS confident_mistakes,
                   COUNT(*) FILTER (WHERE map_labelled) AS map_labelled,
                   COUNT(*) FILTER (WHERE map_labelled AND map_correct) AS map_correct,
                   COUNT(*) FILTER (WHERE mode_labelled) AS mode_labelled,
                   COUNT(*) FILTER (WHERE mode_labelled AND mode_correct) AS mode_correct,
                   archived_at
            FROM scored
            GROUP BY provider, model, reasoning_effort, batch_prompt_version, archived_at
            HAVING archived_at IS NULL OR COUNT(*) FILTER (WHERE status IN ('succeeded', 'failed')) > 0
            ORDER BY archived_at DESC NULLS FIRST, MAX(created_at) DESC
            """;
        return (await connection.QueryAsync<UsageRow>(sql, new { ConfidentAt = confidentAt })).ToList();
    }

    public async Task SetLabelAsync(
        Guid clipId,
        string? playerLegend,
        string[] teammateLegends,
        Guid labelledBy,
        string? apexMap = null,
        string? apexMode = null)
    {
        const string sql = """
            INSERT INTO legend_detection_label (
                clip_id, player_legend, teammate_legends, legend_labelled_at,
                apex_map, apex_map_labelled_at, apex_mode, apex_mode_labelled_at, labelled_by)
            VALUES (
                @ClipId, @PlayerLegend, @TeammateLegends, now(),
                @ApexMap, CASE WHEN @ApexMap IS NOT NULL THEN now() END,
                @ApexMode, CASE WHEN @ApexMode IS NOT NULL THEN now() END,
                @LabelledBy)
            ON CONFLICT (clip_id) DO UPDATE
            SET player_legend = EXCLUDED.player_legend,
                teammate_legends = EXCLUDED.teammate_legends,
                legend_labelled_at = now(),
                apex_map = EXCLUDED.apex_map,
                apex_map_labelled_at = CASE
                    WHEN EXCLUDED.apex_map IS NULL THEN NULL
                    WHEN EXCLUDED.apex_map IS DISTINCT FROM legend_detection_label.apex_map
                      OR legend_detection_label.apex_map_labelled_at IS NULL THEN now()
                    ELSE legend_detection_label.apex_map_labelled_at
                END,
                apex_mode = EXCLUDED.apex_mode,
                apex_mode_labelled_at = CASE
                    WHEN EXCLUDED.apex_mode IS NULL THEN NULL
                    WHEN EXCLUDED.apex_mode IS DISTINCT FROM legend_detection_label.apex_mode
                      OR legend_detection_label.apex_mode_labelled_at IS NULL THEN now()
                    ELSE legend_detection_label.apex_mode_labelled_at
                END,
                labelled_by = EXCLUDED.labelled_by,
                labelled_at = now()
            """;
        await connection.ExecuteAsync(sql, new
        {
            ClipId = clipId,
            PlayerLegend = playerLegend,
            TeammateLegends = teammateLegends,
            ApexMap = apexMap,
            ApexMode = apexMode,
            LabelledBy = labelledBy
        });
    }

    public async Task DeleteLabelAsync(Guid clipId)
    {
        await connection.ExecuteAsync("DELETE FROM legend_detection_label WHERE clip_id = @ClipId", new { ClipId = clipId });
    }

    /// <summary>
    /// Sets the owner's legend on many clips at once, keeping any teammate, map and mode labels a clip already has.
    /// Ids of clips that no longer exist are skipped. Returns how many labels were written.
    /// </summary>
    public async Task<int> SetPlayerLabelsAsync(Guid[] clipIds, string?[] playerLegends, Guid labelledBy)
    {
        const string sql = """
            INSERT INTO legend_detection_label (clip_id, player_legend, legend_labelled_at, labelled_by)
            SELECT input.clip_id, input.player_legend, now(), @LabelledBy
            FROM unnest(@ClipIds::uuid[], @PlayerLegends::text[]) AS input(clip_id, player_legend)
            JOIN clip ON clip.id = input.clip_id
            ON CONFLICT (clip_id) DO UPDATE
            SET player_legend = EXCLUDED.player_legend,
                legend_labelled_at = now(),
                labelled_by = EXCLUDED.labelled_by,
                labelled_at = now()
            """;
        return await connection.ExecuteAsync(sql, new
        {
            ClipIds = clipIds,
            PlayerLegends = playerLegends,
            LabelledBy = labelledBy
        });
    }

    /// <summary>
    /// Sets the Apex map label on many clips at once without modifying legend or mode labels.
    /// Clips without an existing legend label keep <c>legend_labelled_at = NULL</c>.
    /// </summary>
    public async Task<int> SetMapLabelsAsync(Guid[] clipIds, string[] apexMaps, Guid labelledBy)
    {
        const string sql = """
            INSERT INTO legend_detection_label (clip_id, legend_labelled_at, apex_map, apex_map_labelled_at, labelled_by)
            SELECT input.clip_id, NULL, input.apex_map, now(), @LabelledBy
            FROM unnest(@ClipIds::uuid[], @ApexMaps::text[]) AS input(clip_id, apex_map)
            JOIN clip ON clip.id = input.clip_id
            ON CONFLICT (clip_id) DO UPDATE
            SET apex_map = EXCLUDED.apex_map,
                apex_map_labelled_at = now(),
                labelled_by = EXCLUDED.labelled_by
            """;
        return await connection.ExecuteAsync(sql, new
        {
            ClipIds = clipIds,
            ApexMaps = apexMaps,
            LabelledBy = labelledBy
        });
    }

    /// <summary>
    /// Sets the Apex mode label on many clips at once without modifying legend or map labels.
    /// Clips without an existing legend label keep <c>legend_labelled_at = NULL</c>.
    /// </summary>
    public async Task<int> SetModeLabelsAsync(Guid[] clipIds, string[] apexModes, Guid labelledBy)
    {
        const string sql = """
            INSERT INTO legend_detection_label (clip_id, legend_labelled_at, apex_mode, apex_mode_labelled_at, labelled_by)
            SELECT input.clip_id, NULL, input.apex_mode, now(), @LabelledBy
            FROM unnest(@ClipIds::uuid[], @ApexModes::text[]) AS input(clip_id, apex_mode)
            JOIN clip ON clip.id = input.clip_id
            ON CONFLICT (clip_id) DO UPDATE
            SET apex_mode = EXCLUDED.apex_mode,
                apex_mode_labelled_at = now(),
                labelled_by = EXCLUDED.labelled_by
            """;
        return await connection.ExecuteAsync(sql, new
        {
            ClipIds = clipIds,
            ApexModes = apexModes,
            LabelledBy = labelledBy
        });
    }

    /// <summary>
    /// Each clip's latest succeeded run outside evals, which is the legend the rest of Reelshelf uses for it, such
    /// as in clip summaries. If the latest run (e.g. an escalation) produced no map or mode, falls back to the latest
    /// succeeded run that did so the baseline page still has a starting suggestion.
    /// </summary>
    public async Task<List<LegendDetectionRunRow>> GetCurrentResultsAsync(List<Guid> clipIds)
    {
        if (clipIds.Count == 0)
        {
            return [];
        }

        const string sql = """
            SELECT DISTINCT ON (run.clip_id)
                   run.id, run.clip_id, run.trigger, run.provider, run.model, run.reasoning_effort, run.prompt_version,
                   run.status, run.attempts, run.frame_count, run.hud_detected,
                   run.player_legend, run.player_legend_confidence, run.player_name, run.player_name_confidence,
                   run.teammates::text AS teammates,
                   COALESCE(run.apex_map, ctx.apex_map) AS apex_map,
                   CASE WHEN run.apex_map IS NOT NULL THEN run.apex_map_confidence ELSE ctx.apex_map_confidence END AS apex_map_confidence,
                   COALESCE(run.apex_mode, ctx.apex_mode) AS apex_mode,
                   CASE WHEN run.apex_mode IS NOT NULL THEN run.apex_mode_confidence ELSE ctx.apex_mode_confidence END AS apex_mode_confidence,
                   run.raw_response, run.input_tokens, run.cached_input_tokens, run.cache_write_input_tokens,
                   run.output_tokens, run.cost_usd, run.duration_ms, run.error, run.eval_id,
                   run.created_at, run.started_at, run.completed_at
            FROM legend_detection_run run
            LEFT JOIN LATERAL (
                SELECT prev.apex_map, prev.apex_map_confidence, prev.apex_mode, prev.apex_mode_confidence
                FROM legend_detection_run prev
                WHERE prev.clip_id = run.clip_id AND prev.archived_at IS NULL AND prev.status = 'succeeded'
                  AND prev.trigger <> 'eval' AND (prev.apex_map IS NOT NULL OR prev.apex_mode IS NOT NULL)
                ORDER BY prev.completed_at DESC
                LIMIT 1
            ) ctx ON run.apex_map IS NULL AND run.apex_mode IS NULL
            WHERE run.clip_id = ANY(@ClipIds) AND run.archived_at IS NULL AND run.status = 'succeeded' AND run.trigger <> 'eval'
            ORDER BY run.clip_id, run.completed_at DESC
            """;
        return (await connection.QueryAsync<LegendDetectionRunRow>(sql, new { ClipIds = clipIds })).ToList();
    }

    /// <summary>
    /// Clears the legend label for these clips, preserving any map/mode labels and removing rows left completely empty.
    /// Uses disjoint DELETE and UPDATE CTEs so the same row is never modified twice in one statement.
    /// </summary>
    public async Task<int> DeleteLabelsAsync(Guid[] clipIds)
    {
        const string sql = """
            WITH removed AS (
                DELETE FROM legend_detection_label
                WHERE clip_id = ANY(@ClipIds)
                  AND legend_labelled_at IS NOT NULL
                  AND apex_map_labelled_at IS NULL
                  AND apex_mode_labelled_at IS NULL
                RETURNING clip_id
            ),
            updated AS (
                UPDATE legend_detection_label
                SET player_legend = NULL, teammate_legends = '{}', legend_labelled_at = NULL
                WHERE clip_id = ANY(@ClipIds)
                  AND legend_labelled_at IS NOT NULL
                  AND (apex_map_labelled_at IS NOT NULL OR apex_mode_labelled_at IS NOT NULL)
                RETURNING clip_id
            )
            SELECT (SELECT COUNT(*)::int FROM removed) + (SELECT COUNT(*)::int FROM updated)
            """;
        return await connection.ExecuteScalarAsync<int>(sql, new { ClipIds = clipIds });
    }

    public async Task<int> ClearMapLabelsAsync(Guid[] clipIds)
    {
        const string sql = """
            WITH removed AS (
                DELETE FROM legend_detection_label
                WHERE clip_id = ANY(@ClipIds)
                  AND apex_map_labelled_at IS NOT NULL
                  AND legend_labelled_at IS NULL
                  AND apex_mode_labelled_at IS NULL
                RETURNING clip_id
            ),
            updated AS (
                UPDATE legend_detection_label
                SET apex_map = NULL, apex_map_labelled_at = NULL
                WHERE clip_id = ANY(@ClipIds)
                  AND apex_map_labelled_at IS NOT NULL
                  AND (legend_labelled_at IS NOT NULL OR apex_mode_labelled_at IS NOT NULL)
                RETURNING clip_id
            )
            SELECT (SELECT COUNT(*)::int FROM removed) + (SELECT COUNT(*)::int FROM updated)
            """;
        return await connection.ExecuteScalarAsync<int>(sql, new { ClipIds = clipIds });
    }

    public async Task<int> ClearModeLabelsAsync(Guid[] clipIds)
    {
        const string sql = """
            WITH removed AS (
                DELETE FROM legend_detection_label
                WHERE clip_id = ANY(@ClipIds)
                  AND apex_mode_labelled_at IS NOT NULL
                  AND legend_labelled_at IS NULL
                  AND apex_map_labelled_at IS NULL
                RETURNING clip_id
            ),
            updated AS (
                UPDATE legend_detection_label
                SET apex_mode = NULL, apex_mode_labelled_at = NULL
                WHERE clip_id = ANY(@ClipIds)
                  AND apex_mode_labelled_at IS NOT NULL
                  AND (legend_labelled_at IS NOT NULL OR apex_map_labelled_at IS NOT NULL)
                RETURNING clip_id
            )
            SELECT (SELECT COUNT(*)::int FROM removed) + (SELECT COUNT(*)::int FROM updated)
            """;
        return await connection.ExecuteScalarAsync<int>(sql, new { ClipIds = clipIds });
    }

    /// <summary>
    /// Each run's cost: what the provider billed, else its tokens at the model's prices, else null when the model
    /// has no input or output price. Cached and cache-write tokens are part of input_tokens and fall back to the
    /// input price.
    /// </summary>
    internal const string RunCostSql = """
        COALESCE(run.cost_usd, (
            GREATEST(COALESCE(run.input_tokens, 0) - COALESCE(run.cached_input_tokens, 0)
                     - COALESCE(run.cache_write_input_tokens, 0), 0) * price.input_per_mtok
            + COALESCE(run.cached_input_tokens, 0) * COALESCE(price.cached_input_per_mtok, price.input_per_mtok)
            + COALESCE(run.cache_write_input_tokens, 0) * COALESCE(price.cache_write_per_mtok, price.input_per_mtok)
            + COALESCE(run.output_tokens, 0) * price.output_per_mtok) / 1000000)
        """;

    /// <summary>
    /// Every eval with its results, newest first. A run is scored when it has finished on a clip that is still
    /// labelled: it is correct when its owner's legend matches the label, and a failed run counts as wrong.
    /// Scoring reads the labels as they are now, so correcting the baseline re-scores every eval. Latency covers
    /// the model call of succeeded runs only.
    /// </summary>
    public async Task<List<EvalRow>> GetEvalsAsync(double confidentAt)
    {
        string sql = $$"""
            WITH scored AS (
                SELECT run.*,
                       label.legend_labelled_at IS NOT NULL AND run.status IN ('succeeded', 'failed') AS scored,
                       label.legend_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.player_legend IS NOT DISTINCT FROM label.player_legend AS correct,
                       label.legend_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.player_legend IS DISTINCT FROM label.player_legend
                           AND run.player_legend IS NOT NULL
                           AND run.player_legend_confidence >= @ConfidentAt AS confident_mistake,
                       label.apex_map_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.apex_map IS NOT NULL AS map_scored,
                       label.apex_map_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.apex_map IS NOT NULL
                           AND run.apex_map = label.apex_map AS map_correct,
                       label.apex_map_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.apex_map IS NOT NULL
                           AND run.apex_map IS DISTINCT FROM label.apex_map
                           AND run.apex_map_confidence >= @ConfidentAt AS map_confident_mistake,
                       label.apex_mode_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.apex_mode IS NOT NULL AS mode_scored,
                       label.apex_mode_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.apex_mode IS NOT NULL
                           AND run.apex_mode = label.apex_mode AS mode_correct,
                       label.apex_mode_labelled_at IS NOT NULL AND run.status = 'succeeded'
                           AND run.apex_mode IS NOT NULL
                           AND run.apex_mode IS DISTINCT FROM label.apex_mode
                           AND run.apex_mode_confidence >= @ConfidentAt AS mode_confident_mistake,
                       {{RunCostSql}} AS cost
                FROM legend_detection_run run
                LEFT JOIN legend_detection_label label ON label.clip_id = run.clip_id
                LEFT JOIN legend_model_price price ON price.provider = run.provider AND price.model = run.model
                WHERE run.eval_id IS NOT NULL
            )
            SELECT eval.id, eval.provider, eval.model, eval.reasoning_effort, eval.created_at,
                   COUNT(run.id) AS runs,
                   COUNT(*) FILTER (WHERE run.status = 'succeeded') AS succeeded,
                   COUNT(*) FILTER (WHERE run.status = 'failed') AS failed,
                   COUNT(*) FILTER (WHERE run.status IN ('pending', 'running')) AS queued,
                   COUNT(*) FILTER (WHERE run.scored) AS scored,
                   COUNT(*) FILTER (WHERE run.correct) AS correct,
                   COUNT(*) FILTER (WHERE run.confident_mistake) AS confident_mistakes,
                   COUNT(*) FILTER (WHERE run.map_scored) AS map_scored,
                   COUNT(*) FILTER (WHERE run.map_correct) AS map_correct,
                   COUNT(*) FILTER (WHERE run.map_confident_mistake) AS map_confident_mistakes,
                   COUNT(*) FILTER (WHERE run.mode_scored) AS mode_scored,
                   COUNT(*) FILTER (WHERE run.mode_correct) AS mode_correct,
                   COUNT(*) FILTER (WHERE run.mode_confident_mistake) AS mode_confident_mistakes,
                   COALESCE(SUM(run.input_tokens), 0) AS input_tokens,
                   COALESCE(SUM(run.cached_input_tokens), 0) AS cached_input_tokens,
                   COALESCE(SUM(run.cache_write_input_tokens), 0) AS cache_write_input_tokens,
                   COALESCE(SUM(run.output_tokens), 0) AS output_tokens,
                   SUM(run.cost) AS cost_usd,
                   COUNT(*) FILTER (WHERE run.status = 'succeeded' AND run.cost IS NULL) AS unpriced,
                   COUNT(*) FILTER (WHERE run.cost_usd IS NOT NULL) AS billed,
                   (PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY run.duration_ms)
                       FILTER (WHERE run.status = 'succeeded'))::int AS p50_duration_ms,
                   (PERCENTILE_CONT(0.95) WITHIN GROUP (ORDER BY run.duration_ms)
                       FILTER (WHERE run.status = 'succeeded'))::int AS p95_duration_ms,
                   MIN(run.started_at) AS first_started_at,
                   MAX(run.completed_at) AS last_completed_at,
                   COALESCE(ARRAY_AGG(DISTINCT run.prompt_version) FILTER (WHERE run.prompt_version IS NOT NULL),
                            '{}') AS prompt_versions
            FROM legend_eval eval
            LEFT JOIN scored run ON run.eval_id = eval.id
            GROUP BY eval.id
            ORDER BY eval.created_at DESC
            """;
        return (await connection.QueryAsync<EvalRow>(sql, new { ConfidentAt = confidentAt })).ToList();
    }

    /// <summary>
    /// Two evals' finished runs side by side on every labelled clip both have answered, with each run's cost, so a
    /// cascade (the first model, escalating unsure answers to the second) can be worked out without new runs.
    /// </summary>
    public async Task<List<CascadeRow>> GetCascadeRowsAsync(Guid firstEvalId, Guid escalationEvalId)
    {
        string sql = $$"""
            WITH first_run AS (
                SELECT run.clip_id, run.status, run.player_legend, run.player_legend_confidence, run.hud_detected,
                       run.duration_ms, {{RunCostSql}} AS cost
                FROM legend_detection_run run
                LEFT JOIN legend_model_price price ON price.provider = run.provider AND price.model = run.model
                WHERE run.eval_id = @FirstEvalId AND run.status IN ('succeeded', 'failed')
            ),
            escalation_run AS (
                SELECT run.clip_id, run.status, run.player_legend, run.duration_ms, {{RunCostSql}} AS cost
                FROM legend_detection_run run
                LEFT JOIN legend_model_price price ON price.provider = run.provider AND price.model = run.model
                WHERE run.eval_id = @EscalationEvalId AND run.status IN ('succeeded', 'failed')
            )
            SELECT label.clip_id, label.player_legend AS label_legend,
                   first_run.status AS first_status, first_run.player_legend AS first_legend,
                   first_run.player_legend_confidence AS first_confidence,
                   first_run.hud_detected AS first_hud_detected, first_run.duration_ms AS first_duration_ms,
                   first_run.cost AS first_cost_usd,
                   escalation_run.status AS escalation_status, escalation_run.player_legend AS escalation_legend,
                   escalation_run.duration_ms AS escalation_duration_ms, escalation_run.cost AS escalation_cost_usd
            FROM legend_detection_label label
            JOIN first_run ON first_run.clip_id = label.clip_id
            JOIN escalation_run ON escalation_run.clip_id = label.clip_id
            WHERE label.legend_labelled_at IS NOT NULL
            """;
        return (await connection.QueryAsync<CascadeRow>(sql,
            new { FirstEvalId = firstEvalId, EscalationEvalId = escalationEvalId })).ToList();
    }

    /// <summary>
    /// An eval's wrong answers on clips that are labelled for <paramref name="field"/> (<c>legend</c>, <c>map</c>,
    /// or <c>mode</c>): for legend, failed runs and legend mismatches; for map/mode, succeeded runs that returned a
    /// map/mode different from the label.
    /// </summary>
    public async Task<List<EvalMissRow>> GetEvalMissesAsync(Guid evalId, string field = "legend")
    {
        string condition = field switch
        {
            "map" => """
                label.apex_map_labelled_at IS NOT NULL
                AND run.status = 'succeeded'
                AND run.apex_map IS NOT NULL
                AND run.apex_map IS DISTINCT FROM label.apex_map
                """,
            "mode" => """
                label.apex_mode_labelled_at IS NOT NULL
                AND run.status = 'succeeded'
                AND run.apex_mode IS NOT NULL
                AND run.apex_mode IS DISTINCT FROM label.apex_mode
                """,
            _ => """
                label.legend_labelled_at IS NOT NULL
                AND (run.status = 'failed'
                     OR (run.status = 'succeeded' AND run.player_legend IS DISTINCT FROM label.player_legend))
                """
        };
        string orderBy = field switch
        {
            "map" => "run.apex_map_confidence DESC NULLS LAST",
            "mode" => "run.apex_mode_confidence DESC NULLS LAST",
            _ => "run.status = 'failed', run.player_legend_confidence DESC NULLS LAST"
        };

        string sql = $"""
            SELECT run.id AS run_id, run.clip_id, clip.video_id, clip.video_host, clip.video_version, clip.video_codecs, clip.video_height,
                   clip.video_state, {ClipVideoColumns.ThumbnailsReadySql("clip")},
                   clip.title, run.status, run.hud_detected,
                   run.player_legend, run.player_legend_confidence, run.error, label.player_legend AS label_legend,
                   run.apex_map, run.apex_map_confidence, label.apex_map AS label_apex_map,
                   run.apex_mode, run.apex_mode_confidence, label.apex_mode AS label_apex_mode
            FROM legend_detection_run run
            JOIN legend_detection_label label ON label.clip_id = run.clip_id
            JOIN clip ON clip.id = run.clip_id
            WHERE run.eval_id = @EvalId
              AND ({condition})
            ORDER BY {orderBy}
            """;
        return (await connection.QueryAsync<EvalMissRow>(sql, new { EvalId = evalId })).ToList();
    }

    public async Task<bool> EvalExistsAsync(Guid evalId)
    {
        return await connection.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM legend_eval WHERE id = @EvalId)", new { EvalId = evalId });
    }

    /// <summary>
    /// The prices set so far, plus an empty entry for each provider and model an eval has used without one, so the
    /// page can ask for it. Models whose every finished run was billed by the provider need no price and are left
    /// out unless one was set.
    /// </summary>
    public async Task<List<PriceRow>> GetPricesAsync()
    {
        const string sql = """
            SELECT price.provider, price.model, price.input_per_mtok, price.cached_input_per_mtok,
                   price.cache_write_per_mtok, price.output_per_mtok
            FROM legend_model_price price
            UNION ALL
            SELECT DISTINCT eval.provider, eval.model, NULL::numeric, NULL::numeric, NULL::numeric, NULL::numeric
            FROM legend_eval eval
            WHERE NOT EXISTS (SELECT 1 FROM legend_model_price price
                              WHERE price.provider = eval.provider AND price.model = eval.model)
              AND EXISTS (SELECT 1 FROM legend_detection_run run
                          WHERE run.eval_id = eval.id AND run.status = 'succeeded' AND run.cost_usd IS NULL)
            ORDER BY provider, model
            """;
        return (await connection.QueryAsync<PriceRow>(sql)).ToList();
    }

    public async Task SetPriceAsync(PriceRow price)
    {
        const string sql = """
            INSERT INTO legend_model_price (provider, model, input_per_mtok, cached_input_per_mtok,
                                            cache_write_per_mtok, output_per_mtok)
            VALUES (@Provider, @Model, @InputPerMtok, @CachedInputPerMtok, @CacheWritePerMtok, @OutputPerMtok)
            ON CONFLICT (provider, model) DO UPDATE
            SET input_per_mtok = EXCLUDED.input_per_mtok,
                cached_input_per_mtok = EXCLUDED.cached_input_per_mtok,
                cache_write_per_mtok = EXCLUDED.cache_write_per_mtok,
                output_per_mtok = EXCLUDED.output_per_mtok,
                updated_at = now()
            """;
        await connection.ExecuteAsync(sql, price);
    }

    /// <summary>
    /// Every labelled clip with its video metadata and ground-truth labels, for exporting an offline eval dataset
    /// without exposing clip owners or account fields.
    /// </summary>
    public async Task<List<EvalDatasetRow>> GetEvalDatasetAsync()
    {
        string sql = $"""
            SELECT clip.id AS clip_id, clip.video_id, clip.video_host, clip.video_version, clip.video_codecs,
                   clip.video_height, clip.video_state, {ClipVideoColumns.ThumbnailsReadySql("clip")},
                   clip.title, clip.length, label.player_legend, label.teammate_legends, label.apex_map, label.apex_mode,
                   label.labelled_at
            FROM legend_detection_label label
            JOIN clip ON clip.id = label.clip_id
            WHERE label.legend_labelled_at IS NOT NULL
            ORDER BY clip.id
            """;
        return (await connection.QueryAsync<EvalDatasetRow>(sql)).ToList();
    }

    public async Task<List<LabelRow>> GetLabelsAsync(List<Guid> clipIds)
    {
        if (clipIds.Count == 0)
        {
            return [];
        }

        const string sql = """
            SELECT clip_id, player_legend, teammate_legends, labelled_at, legend_labelled_at,
                   apex_map, apex_map_labelled_at, apex_mode, apex_mode_labelled_at
            FROM legend_detection_label
            WHERE clip_id = ANY(@ClipIds)
            """;
        return (await connection.QueryAsync<LabelRow>(sql, new { ClipIds = clipIds })).ToList();
    }

    public class EvalDatasetRow : IClipVideoColumns
    {
        public Guid ClipId { get; set; }
        public Guid VideoId { get; set; }
        public string VideoHost { get; set; } = "";
        public int VideoVersion { get; set; } = 1;
        public string? VideoCodecs { get; set; }
        public int? VideoHeight { get; set; }
        public string VideoState { get; set; } = ClipVideoStatus.AwaitingUpload.ToDatabase();
        public ClipVideoStatus VideoStatus => ClipVideoStatuses.FromDatabase(VideoState);
        public bool ThumbnailsReady { get; set; }
        public string? Title { get; set; }
        public int? Length { get; set; }
        public string? PlayerLegend { get; set; }
        public string[] TeammateLegends { get; set; } = [];
        public string? ApexMap { get; set; }
        public string? ApexMode { get; set; }
        public DateTimeOffset LabelledAt { get; set; }
    }

    public class LabelRow
    {
        public Guid ClipId { get; set; }
        public string? PlayerLegend { get; set; }
        public string[] TeammateLegends { get; set; } = [];
        public DateTimeOffset LabelledAt { get; set; }
        public DateTimeOffset? LegendLabelledAt { get; set; }
        public string? ApexMap { get; set; }
        public DateTimeOffset? ApexMapLabelledAt { get; set; }
        public string? ApexMode { get; set; }
        public DateTimeOffset? ApexModeLabelledAt { get; set; }
    }

    public class EvalRow
    {
        public Guid Id { get; set; }
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public string? ReasoningEffort { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public long Runs { get; set; }
        public long Succeeded { get; set; }
        public long Failed { get; set; }
        public long Queued { get; set; }
        public long Scored { get; set; }
        public long Correct { get; set; }
        public long ConfidentMistakes { get; set; }
        public long MapScored { get; set; }
        public long MapCorrect { get; set; }
        public long MapConfidentMistakes { get; set; }
        public long ModeScored { get; set; }
        public long ModeCorrect { get; set; }
        public long ModeConfidentMistakes { get; set; }
        public long InputTokens { get; set; }
        public long CachedInputTokens { get; set; }
        public long CacheWriteInputTokens { get; set; }
        public long OutputTokens { get; set; }
        public decimal? CostUsd { get; set; }
        public long Unpriced { get; set; }
        public long Billed { get; set; }
        public int? P50DurationMs { get; set; }
        public int? P95DurationMs { get; set; }
        public DateTimeOffset? FirstStartedAt { get; set; }
        public DateTimeOffset? LastCompletedAt { get; set; }
        public string[] PromptVersions { get; set; } = [];
    }

    public class CascadeRow
    {
        public Guid ClipId { get; set; }
        public string? LabelLegend { get; set; }
        public string FirstStatus { get; set; } = "";
        public string? FirstLegend { get; set; }
        public float? FirstConfidence { get; set; }
        public bool? FirstHudDetected { get; set; }
        public int? FirstDurationMs { get; set; }
        public decimal? FirstCostUsd { get; set; }
        public string EscalationStatus { get; set; } = "";
        public string? EscalationLegend { get; set; }
        public int? EscalationDurationMs { get; set; }
        public decimal? EscalationCostUsd { get; set; }
    }

    public class EvalMissRow : IClipVideoColumns
    {
        public Guid RunId { get; set; }
        public Guid ClipId { get; set; }
        public Guid VideoId { get; set; }
        public string VideoHost { get; set; } = "";
        public int VideoVersion { get; set; } = 1;
        public string? VideoCodecs { get; set; }
        public int? VideoHeight { get; set; }
        public string VideoState { get; set; } = ClipVideoStatus.AwaitingUpload.ToDatabase();
        public ClipVideoStatus VideoStatus => ClipVideoStatuses.FromDatabase(VideoState);
        public bool ThumbnailsReady { get; set; }
        public string? Title { get; set; }
        public string Status { get; set; } = "";
        public bool? HudDetected { get; set; }
        public string? PlayerLegend { get; set; }
        public float? PlayerLegendConfidence { get; set; }
        public string? Error { get; set; }
        public string? LabelLegend { get; set; }
        public string? ApexMap { get; set; }
        public float? ApexMapConfidence { get; set; }
        public string? LabelApexMap { get; set; }
        public string? ApexMode { get; set; }
        public float? ApexModeConfidence { get; set; }
        public string? LabelApexMode { get; set; }
    }

    public class PriceRow
    {
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public decimal? InputPerMtok { get; set; }
        public decimal? CachedInputPerMtok { get; set; }
        public decimal? CacheWritePerMtok { get; set; }
        public decimal? OutputPerMtok { get; set; }
    }

    public class ReviewClipRow : IClipVideoColumns
    {
        public Guid Id { get; set; }
        public Guid VideoId { get; set; }
        public string VideoHost { get; set; } = "";
        public int VideoVersion { get; set; } = 1;
        public string? VideoCodecs { get; set; }
        public int? VideoHeight { get; set; }
        public string VideoState { get; set; } = ClipVideoStatus.AwaitingUpload.ToDatabase();
        public ClipVideoStatus VideoStatus => ClipVideoStatuses.FromDatabase(VideoState);
        public bool ThumbnailsReady { get; set; }
        public string? Title { get; set; }
        public int? Length { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string OwnerName { get; set; } = "";
    }

    public class LatestRunRow : LegendDetectionRunRow
    {
        public long RunCount { get; set; }
    }

    public class UsageRow
    {
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public string? ReasoningEffort { get; set; }
        public string? PromptVersion { get; set; }
        public long Succeeded { get; set; }
        public long Failed { get; set; }
        public long Queued { get; set; }
        public long InputTokens { get; set; }
        public long CachedInputTokens { get; set; }
        public long OutputTokens { get; set; }
        public int? AverageDurationMs { get; set; }
        public long Labelled { get; set; }
        public long PlayerCorrect { get; set; }
        public long SquadLabelled { get; set; }
        public long TeammatesCorrect { get; set; }
        public long ConfidentMistakes { get; set; }
        public long MapLabelled { get; set; }
        public long MapCorrect { get; set; }
        public long ModeLabelled { get; set; }
        public long ModeCorrect { get; set; }
        public DateTimeOffset? ArchivedAt { get; set; }
    }

    public class ClaimedRunRow : IClipVideoColumns
    {
        public Guid Id { get; set; }
        public Guid ClaimId { get; set; }
        public Guid ClipId { get; set; }
        public Guid VideoId { get; set; }
        public string VideoHost { get; set; } = "";
        public int VideoVersion { get; set; } = 1;
        public string? VideoCodecs { get; set; }
        public int? VideoHeight { get; set; }
        public string VideoState { get; set; } = ClipVideoStatus.AwaitingUpload.ToDatabase();
        public ClipVideoStatus VideoStatus => ClipVideoStatuses.FromDatabase(VideoState);
        public bool ThumbnailsReady { get; set; }
        public string Trigger { get; set; } = "";
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public string? ReasoningEffort { get; set; }
        public int Attempts { get; set; }
    }

    public class LegendDetectionRunRow
    {
        public Guid Id { get; set; }
        public Guid ClipId { get; set; }
        public string Trigger { get; set; } = "";
        public string Provider { get; set; } = "";
        public string Model { get; set; } = "";
        public string? ReasoningEffort { get; set; }
        public string? PromptVersion { get; set; }
        public string Status { get; set; } = "";
        public int Attempts { get; set; }
        public int? FrameCount { get; set; }
        public bool? HudDetected { get; set; }
        public string? PlayerLegend { get; set; }
        public float? PlayerLegendConfidence { get; set; }
        public string? PlayerName { get; set; }
        public float? PlayerNameConfidence { get; set; }
        public string? Teammates { get; set; }
        public string? ApexMap { get; set; }
        public float? ApexMapConfidence { get; set; }
        public string? ApexMode { get; set; }
        public float? ApexModeConfidence { get; set; }
        public string? RawResponse { get; set; }
        public int? InputTokens { get; set; }
        public int? CachedInputTokens { get; set; }
        public int? CacheWriteInputTokens { get; set; }
        public int? OutputTokens { get; set; }
        public decimal? CostUsd { get; set; }
        public int? DurationMs { get; set; }
        public string? Error { get; set; }
        public Guid? EvalId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
    }
}
