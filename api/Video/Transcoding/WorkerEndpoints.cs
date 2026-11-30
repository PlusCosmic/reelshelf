using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Reelshelf.Video.Transcoding;

/// <summary>
/// A job for a worker. <paramref name="LeaseId"/> goes with every report on it. <paramref name="SourceUrl"/> is a
/// presigned GET for the job's input and <paramref name="UploadUrls"/> a presigned PUT for each output, by file name
/// (<c>av1.mp4</c>, <c>thumbnail.jpg</c>, <c>thumbnail_1.jpg</c>..<c>thumbnail_5.jpg</c>, <c>preview.mp4</c>); each PUT
/// signs <c>Content-Type</c> and <c>Cache-Control</c>, which the worker must send as given in
/// reelshelf-docs/video-pipeline/workers-and-jobs.md. Both are null while R2 is not configured.
/// </summary>
public sealed record WorkerJobResponse(
    Guid RunId,
    Guid LeaseId,
    Guid ClipId,
    string Type,
    int VideoVersion,
    int Attempt,
    JsonElement Input,
    string? SourceUrl,
    IReadOnlyDictionary<string, string>? UploadUrls);

public sealed record WorkerProgressRequest(Guid LeaseId, int Percent, bool ThumbnailsReady = false, bool CoverReady = false);

/// <summary>What a streaming worker sends to presign S3 <c>GetPart</c> URLs for parts of an active upload.</summary>
public sealed record WorkerSourcePartsRequest(Guid LeaseId, List<int>? PartNumbers);

public sealed record WorkerSourcePartsResponse(List<PresignedUploadPart> Parts, DateTimeOffset ExpiresAt);

/// <summary>What a finished job produced: its output keys (free-form, by name), the video's length and its size.</summary>
public sealed record WorkerCompleteRequest(Guid LeaseId, JsonElement? Outputs, double LengthSeconds, long SizeBytes);

public sealed record WorkerFailRequest(Guid LeaseId, string Error, bool Retryable);

/// <summary>A job handed back by a worker that is shutting down, without using an attempt.</summary>
public sealed record WorkerReleaseRequest(Guid LeaseId);

/// <summary>
/// The transcode workers' API (reelshelf-docs/video-pipeline/workers-and-jobs.md). Workers authenticate with one of the
/// worker secrets through <see cref="WorkerAuthentication.Policy"/>, never the site cookie, and every endpoint requires it.
/// The endpoints are left out of the OpenAPI document: the worker is not a client of the generated frontend API.
/// Claims, completions, failures and releases are logged with the name of the secret the worker used.
/// </summary>
public static class WorkerEndpoints
{
    /// <summary>
    /// Optional header workers send on <c>POST /api/worker/claim</c> naming comma-separated capabilities they handle
    /// (e.g. <c>stream_transcode</c>); workers that omit it never receive streaming jobs.
    /// </summary>
    public const string CapabilitiesHeader = "X-Reelshelf-Worker-Capabilities";

    /// <summary>The largest <c>outputs</c> object a completion may carry once serialized.</summary>
    public const int MaxOutputsBytes = 64 * 1024;

    public static void MapWorkerEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("worker");
        group.ExcludeFromDescription();

        group.MapPost("/claim", Claim)
            .RequireAuthorization(WorkerAuthentication.Policy)
            .RequireRateLimiting(RateLimitPolicies.Worker);
        group.MapPost("/{runId:guid}/source-parts", PresignSourceParts)
            .RequireAuthorization(WorkerAuthentication.Policy)
            .RequireRateLimiting(RateLimitPolicies.Worker);
        group.MapPost("/{runId:guid}/progress", ReportProgress)
            .RequireAuthorization(WorkerAuthentication.Policy)
            .RequireRateLimiting(RateLimitPolicies.Worker);
        group.MapPost("/{runId:guid}/complete", Complete)
            .RequireAuthorization(WorkerAuthentication.Policy)
            .RequireRateLimiting(RateLimitPolicies.Worker);
        group.MapPost("/{runId:guid}/fail", Fail)
            .RequireAuthorization(WorkerAuthentication.Policy)
            .RequireRateLimiting(RateLimitPolicies.Worker);
        group.MapPost("/{runId:guid}/release", Release)
            .RequireAuthorization(WorkerAuthentication.Policy)
            .RequireRateLimiting(RateLimitPolicies.Worker);
    }

    /// <summary>The next job, or 204 when there is none and the worker should poll again later.</summary>
    private static async Task<Results<Ok<WorkerJobResponse>, NoContent>> Claim(
        HttpRequest request,
        TranscodeQueue queue,
        ClaimsPrincipal user)
    {
        bool supportsStreaming = HasCapability(request, TranscodeRunTypes.StreamTranscode);
        ClaimedTranscodeRun? run = await queue.ClaimAsync(WorkerAuthentication.WorkerName(user), supportsStreaming);
        if (run is null)
        {
            return TypedResults.NoContent();
        }

        return TypedResults.Ok(new WorkerJobResponse(run.RunId, run.LeaseId, run.ClipId, run.Type, run.VideoVersion,
            run.Attempt, run.Input, run.SourceUrl, run.UploadUrls));
    }

    private static bool HasCapability(HttpRequest request, string capability) =>
        request.Headers.TryGetValue(CapabilitiesHeader, out var values) &&
        values.Any(header => (header ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(capability, StringComparer.OrdinalIgnoreCase));

    private static async Task<Results<Ok<WorkerSourcePartsResponse>, BadRequest<string>, NotFound, Conflict<string>>> PresignSourceParts(
        Guid runId,
        WorkerSourcePartsRequest request,
        TranscodeQueue queue)
    {
        if (request.LeaseId == Guid.Empty)
        {
            return TypedResults.BadRequest("lease_id is required");
        }

        PresignedSourcePartsResult result =
            await queue.PresignSourcePartsAsync(runId, request.LeaseId, request.PartNumbers ?? []);
        if (result.Outcome == TranscodeReportOutcome.NotFound)
        {
            return TypedResults.NotFound();
        }

        if (result.Outcome == TranscodeReportOutcome.LeaseLost)
        {
            return TypedResults.Conflict("This job is no longer running under your lease");
        }

        if (result.BadRequest is not null)
        {
            return TypedResults.BadRequest(result.BadRequest);
        }

        return TypedResults.Ok(new WorkerSourcePartsResponse(result.Parts!, result.ExpiresAt!.Value));
    }

    private static async Task<Results<NoContent, BadRequest<string>, NotFound, Conflict<string>>> ReportProgress(
        Guid runId,
        WorkerProgressRequest request,
        TranscodeQueue queue)
    {
        if (request.LeaseId == Guid.Empty)
        {
            return TypedResults.BadRequest("lease_id is required");
        }

        if (request.Percent is < 0 or > 100)
        {
            return TypedResults.BadRequest("percent must be between 0 and 100");
        }

        return ToResult(await queue.ReportProgressAsync(runId, request.LeaseId, request.Percent,
            request.ThumbnailsReady, request.CoverReady));
    }

    private static async Task<Results<NoContent, BadRequest<string>, NotFound, Conflict<string>>> Complete(
        Guid runId,
        WorkerCompleteRequest request,
        TranscodeQueue queue,
        ClaimsPrincipal user)
    {
        if (request.LeaseId == Guid.Empty)
        {
            return TypedResults.BadRequest("lease_id is required");
        }

        if (!double.IsFinite(request.LengthSeconds) || request.LengthSeconds is < 0 or > 86_400)
        {
            return TypedResults.BadRequest("length_seconds must be between 0 and 86400");
        }

        if (request.SizeBytes <= 0)
        {
            return TypedResults.BadRequest("size_bytes must be positive");
        }

        if (request.Outputs is { } outputs &&
            (outputs.ValueKind != JsonValueKind.Object || System.Text.Encoding.UTF8.GetByteCount(outputs.GetRawText()) > MaxOutputsBytes))
        {
            return TypedResults.BadRequest($"outputs must be an object of at most {MaxOutputsBytes} bytes");
        }

        return ToResult(await queue.CompleteAsync(runId, request.LeaseId, request.Outputs, request.LengthSeconds,
            request.SizeBytes, WorkerAuthentication.WorkerName(user)));
    }

    private static async Task<Results<NoContent, BadRequest<string>, NotFound, Conflict<string>>> Fail(
        Guid runId,
        WorkerFailRequest request,
        TranscodeQueue queue,
        ClaimsPrincipal user)
    {
        if (request.LeaseId == Guid.Empty)
        {
            return TypedResults.BadRequest("lease_id is required");
        }

        if (string.IsNullOrWhiteSpace(request.Error))
        {
            return TypedResults.BadRequest("error is required");
        }

        return ToResult(await queue.FailAsync(runId, request.LeaseId, request.Error.Trim(), request.Retryable,
            WorkerAuthentication.WorkerName(user)));
    }

    /// <summary>
    /// Hands a job back because the worker is shutting down, not because the job failed: it is claimable again at
    /// once and the attempt is refunded (see <see cref="TranscodeQueue.ReleaseAsync"/>). Workers report real
    /// failures, crashes included, through <c>/fail</c>.
    /// </summary>
    private static async Task<Results<NoContent, BadRequest<string>, NotFound, Conflict<string>>> Release(
        Guid runId,
        WorkerReleaseRequest request,
        TranscodeQueue queue,
        ClaimsPrincipal user)
    {
        if (request.LeaseId == Guid.Empty)
        {
            return TypedResults.BadRequest("lease_id is required");
        }

        return ToResult(await queue.ReleaseAsync(runId, request.LeaseId, WorkerAuthentication.WorkerName(user)));
    }

    /// <summary>
    /// 409 tells the worker its lease is gone (the job was reclaimed or has ended) and it should drop the job.
    /// </summary>
    private static Results<NoContent, BadRequest<string>, NotFound, Conflict<string>> ToResult(TranscodeReportOutcome outcome) =>
        outcome switch
        {
            TranscodeReportOutcome.Applied => TypedResults.NoContent(),
            TranscodeReportOutcome.NotFound => TypedResults.NotFound(),
            _ => TypedResults.Conflict("This job is no longer running under your lease")
        };
}

public static class WorkerSetup
{
    /// <summary>
    /// The transcode queue and the worker API's authentication. The worker endpoints stay mapped in the
    /// <c>OpenApi</c> environment but out of the document, and with no secret there they refuse everything; nothing
    /// here runs in the background, since workers pull jobs and each claim reclaims stale ones.
    /// </summary>
    public static void AddTranscodeWorkers(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<TranscodingOptions>()
            .Bind(builder.Configuration.GetSection(TranscodingOptions.SectionName))
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<TranscodingOptions>, TranscodingOptionsValidation>();
        builder.Services.Configure<WorkerOptions>(builder.Configuration.GetSection(WorkerOptions.SectionName));
        builder.Services.AddHostedService<WorkerSecretsCheck>();
        builder.Services.AddScoped<TranscodeStatements>();
        builder.Services.AddScoped<TranscodeQueue>();

        builder.Services.AddAuthentication()
            .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, WorkerAuthentication>(
                WorkerAuthentication.SchemeName, configureOptions: null);
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(WorkerAuthentication.Policy, policy => policy
                .AddAuthenticationSchemes(WorkerAuthentication.SchemeName)
                .RequireAuthenticatedUser()
                .RequireClaim(WorkerAuthentication.WorkerClaim));
    }
}
