using Microsoft.AspNetCore.Http.HttpResults;
using Reelshelf.Auth;

namespace Reelshelf.Moderation;

/// <summary>Email is optional, so the reporter can hear the outcome or be asked for more.</summary>
public sealed record ContentReportRequest(string Reason, string? Details, string? Email);

/// <summary>
/// A report as the admin queue shows it. <see cref="ShareUrl"/> is withheld for child-safety reports, and is null while
/// the link is hidden (<see cref="ShareHidden"/>) by an open child-safety or terrorism report.
/// </summary>
public sealed record AdminContentReport(
    Guid Id,
    string Reason,
    string Details,
    string? ReporterEmail,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    string? ResolvedByName,
    string? ResolutionNote,
    Guid? ClipId,
    string? ClipTitle,
    Guid? OwnerId,
    string? OwnerName,
    string? ShareUrl,
    bool ShareHidden,
    bool SharingBlocked,
    int OpenReportsOnClip,
    bool OwnerSuspended,
    AdminContentReportEvidence? Evidence);

/// <summary>
/// A removed clip's evidence: <see cref="Status"/> is <c>pending</c> while it is copied and taken off public storage,
/// then <c>preserved</c>, or <c>failed</c> after every attempt. <see cref="CdnPurge"/> is <c>not_configured</c> when the
/// media domain still has to be purged by hand.
/// </summary>
public sealed record AdminContentReportEvidence(string Status, string? Error, string? CdnPurge, DateTimeOffset DeleteAfter);

public sealed record ResolveContentReportRequest(string? Note);

public static class ContentReportEndpoints
{
    private const int ListLimit = 100;

    public static void MapContentReportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("shared-clips/{token}/reports", ReportSharedClip)
            .WithName("ReportSharedClip")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.ContentReport);

        // The site cookie or the monitor app's device token, never an app session (CookieOrMonitorDevice alone, with no
        // default policy beside it); RequirePermission keeps it to Admins.
        RouteGroupBuilder admin = app.MapGroup("admin/reports")
            .RequireAuthorization(AuthorizationPolicies.CookieOrMonitorDevice)
            .RequirePermission(Permissions.AdminReports);

        admin.MapGet("", ListReports).WithName("ListContentReports");
        admin.MapPost("{reportId:guid}/take-down", TakeDown).WithName("TakeDownContentReport");
        admin.MapPost("{reportId:guid}/dismiss", Dismiss).WithName("DismissContentReport");
        admin.MapPost("{reportId:guid}/remove", Remove).WithName("RemoveContentReportClip");
    }

    private static async Task<Results<NoContent, NotFound>> ReportSharedClip(
        string token,
        ContentReportRequest request,
        ContentReportService reports)
    {
        bool filed = await reports.Report(token, request.Reason, request.Details, request.Email);
        return filed ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    /// <summary>Open reports oldest first, or with <paramref name="resolved"/> the latest dealt with.</summary>
    private static async Task<Ok<List<AdminContentReport>>> ListReports(
        ContentReportStatements statements,
        bool? resolved)
    {
        List<ContentReportRow> rows = await statements.List(open: resolved != true, ListLimit);
        return TypedResults.Ok(rows.Select(ToReport).ToList());
    }

    private static async Task<Ok<AdminContentReport>> TakeDown(
        Guid reportId,
        ResolveContentReportRequest request,
        AuthenticatedUser admin,
        ContentReportService reports,
        ContentReportStatements statements)
    {
        await reports.TakeDown(admin, reportId, request.Note);
        return TypedResults.Ok(ToReport((await statements.Get(reportId))!));
    }

    private static async Task<Ok<AdminContentReport>> Remove(
        Guid reportId,
        ResolveContentReportRequest request,
        AuthenticatedUser admin,
        ContentReportService reports,
        ContentReportStatements statements)
    {
        await reports.Remove(admin, reportId, request.Note);
        return TypedResults.Ok(ToReport((await statements.Get(reportId))!));
    }

    private static async Task<Ok<AdminContentReport>> Dismiss(
        Guid reportId,
        ResolveContentReportRequest request,
        AuthenticatedUser admin,
        ContentReportService reports,
        ContentReportStatements statements)
    {
        await reports.Dismiss(admin, reportId, request.Note);
        return TypedResults.Ok(ToReport((await statements.Get(reportId))!));
    }

    private static AdminContentReport ToReport(ContentReportRow row)
    {
        // Admins are never handed a link to suspected child sexual abuse material: it is reported to the authorities,
        // not reviewed here.
        string? shareUrl = row.ActiveShareToken is { } token && row.Reason != ContentReportReasons.ChildSafety
            ? $"/share/{token}"
            : null;
        return new AdminContentReport(row.Id, row.Reason, row.Details, row.ReporterEmail, row.Status, row.CreatedAt,
            row.ResolvedAt, row.ResolvedByName, row.ResolutionNote, row.ClipId, row.ClipTitle, row.ClipOwnerId,
            row.OwnerName, shareUrl, row.ShareHidden, row.SharingBlocked, row.OpenReportsOnClip, row.OwnerSuspended,
            row.EvidenceStatus is { } status && row.EvidenceDeleteAfter is { } deleteAfter
                ? new AdminContentReportEvidence(status, row.EvidenceError, row.EvidenceCdnPurge, deleteAfter)
                : null);
    }
}
