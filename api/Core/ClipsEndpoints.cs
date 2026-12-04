using Microsoft.AspNetCore.Http.HttpResults;
using Reelshelf.ApexLegends.LegendDetection;
using Reelshelf.Core.Models;
using System.Security.Claims;
using Reelshelf.Auth;
using Reelshelf.Devices;

namespace Reelshelf.Core;

public static class ClipsEndpoints
{
    public static void MapClipsEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("clips")
            .RequireAuthorization();

        group.MapGet("library", GetLibrary).WithName("GetClipLibrary");
        group.MapGet("", GetClips).WithName("GetClips");
        group.MapPost("categories/{categoryId:guid}/videos", CreateVideo).WithName("CreateVideo")
            .RequireAuthorization(AuthorizationPolicies.CookieOrDevice)
            .RequirePermission(Permissions.ClipsCreate)
            .RequireRateLimiting(RateLimitPolicies.ClipPrepare);
        group.MapPost("categories/{categoryId:guid}/videos/duplicates", FindDuplicateVideos).WithName("FindDuplicateVideos")
            .RequirePermission(Permissions.ClipsCreate);
        group.MapGet("videos/{clipId:guid}", GetVideoById).WithName("GetVideoById");
        group.MapPost("videos/{clipId:guid}/share", ShareVideo).WithName("ShareVideo");
        group.MapPost("videos/{clipId:guid}/view", MarkVideoAsViewed).WithName("MarkVideoAsViewed");
        group.MapPost("videos/{clipId:guid}/tags", AddTagToClip).WithName("AddTagToClip")
            .RequirePermission(Permissions.ClipsEdit);
        group.MapDelete("videos/{clipId:guid}/tags/{tag}", RemoveTagFromClip).WithName("RemoveTagFromClip")
            .RequirePermission(Permissions.ClipsEdit);
        group.MapGet("tags/top", GetTopTags).WithName("GetTopTags");
        group.MapGet("legends", GetClipLegends).WithName("GetClipLegends");
        group.MapPatch("videos/{clipId:guid}/title", UpdateClipTitle).WithName("UpdateClipTitle")
            .RequirePermission(Permissions.ClipsEdit);
        group.MapPost("move", MoveClips).WithName("MoveClips")
            .RequirePermission(Permissions.ClipsEdit);
        // The uploader cancels an upload by deleting the clip it just prepared; a device can delete nothing else.
        group.MapDelete("videos/{clipId:guid}", DeleteClip).WithName("DeleteClip")
            .RequireAuthorization(AuthorizationPolicies.CookieOrDevice)
            .RequirePermission(Permissions.ClipsDelete);
    }

    /// <summary>
    /// Moves clips to another book: the ids given, or every clip matching the filter. Answers the ones it moved, each
    /// with the book it came from so the move can be undone, and the ones the book already held a copy of.
    /// </summary>
    private static async Task<Ok<MoveClipsResponse>> MoveClips(
        ClipMoveService moveService,
        AuthenticatedUser user,
        MoveClipsRequest request)
    {
        return TypedResults.Ok(await moveService.Move(user.Id, request));
    }

    private static async Task<Ok<ClipLibraryResponse>> GetLibrary(
        ClipLibraryService libraryService,
        AuthenticatedUser user)
    {
        return TypedResults.Ok(await libraryService.GetLibrary(user.Id));
    }

    /// <summary>
    /// A page of the caller's clips. Omit categoryId to search and filter the whole archive; the grids
    /// page through this rather than filtering a preview payload client-side.
    /// search matches a clip's title, one of its tags, or its category name. legend keeps the Apex clips played as
    /// that legend (any spelling <c>ApexLegendNames</c> recognizes); an unknown one is a bad request.
    /// </summary>
    private static async Task<Results<Ok<PagedClipsResponse>, BadRequest<string>>> GetClips(
        ClipService clipService,
        AuthenticatedUser user,
        int page = 1,
        int pageSize = 48,
        Guid? categoryId = null,
        string[]? tags = null,
        string? search = null,
        bool unviewedOnly = false,
        ClipSortOrder sortOrder = ClipSortOrder.DateDescending,
        DateTimeOffset? startDate = null,
        DateTimeOffset? endDate = null,
        string? legend = null)
    {
        string? canonicalLegend = ApexLegendNames.Canonicalize(legend);
        if (!string.IsNullOrWhiteSpace(legend) && canonicalLegend is null)
        {
            return TypedResults.BadRequest("Unknown legend");
        }

        if (page < 1)
        {
            return TypedResults.BadRequest("Page must be greater than zero");
        }

        if (pageSize < 1 || pageSize > 100)
        {
            return TypedResults.BadRequest("Page size must be between 1 and 100");
        }

        List<string>? tagList = tags?.ToList();
        return TypedResults.Ok(
            await clipService.GetClips(user.Id, categoryId, page, pageSize, tagList, search, unviewedOnly, sortOrder, startDate, endDate, canonicalLegend));
    }

    private static async Task<Results<Ok<CreateClipResponse>, Conflict<string>, BadRequest<string>>> CreateVideo(
        ClipService clipService,
        Guid categoryId,
        AuthenticatedUser user,
        string videoTitle,
        long fileSize,
        DateTimeOffset? createdAt = null,
        string? md5Hash = null,
        double? durationSeconds = null)
    {
        if (fileSize <= 0)
        {
            return TypedResults.BadRequest("File size must be greater than zero");
        }

        if (durationSeconds is { } duration && (!double.IsFinite(duration) || duration <= 0))
        {
            return TypedResults.BadRequest("Duration must be greater than zero");
        }

        CreateClipResponse? result = await clipService.CreateClip(categoryId, videoTitle, user.Id,
            createdAt ?? DateTimeOffset.UtcNow, fileSize, md5Hash, durationSeconds: durationSeconds);
        if (result is null)
        {
            return TypedResults.Conflict("A video with this MD5 hash already exists");
        }

        return TypedResults.Ok(result);
    }

    /// <summary>
    /// The MD5 hashes, of up to <see cref="MaxDuplicateHashes"/> files about to be uploaded to the category, that the
    /// caller already has a clip of there. Creating such a clip would answer 409, so the uploader skips it.
    /// </summary>
    private static async Task<Results<Ok<FindDuplicateVideosResponse>, BadRequest<string>>> FindDuplicateVideos(
        ClipService clipService,
        Guid categoryId,
        AuthenticatedUser user,
        FindDuplicateVideosRequest request)
    {
        if (request.Md5Hashes is null || request.Md5Hashes.Count > MaxDuplicateHashes)
        {
            return TypedResults.BadRequest($"Send between 0 and {MaxDuplicateHashes} hashes");
        }

        IReadOnlyList<string> duplicates = await clipService.FindDuplicateMd5Hashes(user.Id, categoryId, request.Md5Hashes);
        return TypedResults.Ok(new FindDuplicateVideosResponse(duplicates));
    }

    private static async Task<Results<Ok<Clip>, NotFound>> GetVideoById(
        ClipService clipService,
        AuthenticatedUser user,
        Guid clipId)
    {
        Clip? clip = await clipService.GetClipById(clipId, user.Id);
        if (clip is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(clip);
    }

    private static async Task<Results<Ok<ClipShareResponse>, NotFound>> ShareVideo(
        ClipService clipService,
        AuthenticatedUser user,
        Guid clipId)
    {
        ClipShareResponse? response = await clipService.CreateOrGetShare(clipId, user.Id);
        if (response is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(response);
    }

    private static async Task<Results<Ok<Clip>, NotFound>> AddTagToClip(
        ClipService clipService,
        AuthenticatedUser user,
        Guid clipId,
        AddTagRequest request)
    {
        Clip? updated = await clipService.AddTagToClip(clipId, user.Id, request.Tag);
        if (updated is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(updated);
    }

    private static async Task<Results<Ok<Clip>, NotFound>> RemoveTagFromClip(
        ClipService clipService,
        AuthenticatedUser user,
        Guid clipId,
        string tag)
    {
        Clip? updated = await clipService.RemoveTagFromClip(clipId, user.Id, tag);
        if (updated is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(updated);
    }

    private static async Task<Results<Ok<Clip>, NotFound>> UpdateClipTitle(
        ClipService clipService,
        AuthenticatedUser user,
        Guid clipId,
        UpdateTitleRequest request)
    {
        Clip? updated = await clipService.UpdateClipTitle(clipId, user.Id, request.Title);
        if (updated is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(updated);
    }

    private static async Task<Ok<List<TopTag>>> GetTopTags(
        ClipService clipService,
        AuthenticatedUser user,
        Guid? categoryId = null)
    {
        return TypedResults.Ok(await clipService.GetTopTags(user.Id, categoryId));
    }

    /// <summary>The legends the caller played across their Apex clips, most played first, for the Apex book's filter.</summary>
    private static async Task<Ok<List<LegendCount>>> GetClipLegends(
        ClipService clipService,
        AuthenticatedUser user)
    {
        return TypedResults.Ok(await clipService.GetLegendCounts(user.Id));
    }

    private static async Task<Results<Ok, NotFound>> MarkVideoAsViewed(
        ClipService clipService,
        AuthenticatedUser user,
        Guid clipId)
    {
        bool success = await clipService.MarkClipAsViewed(clipId, user.Id);
        if (!success)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok();
    }

    private static async Task<Results<Ok, NotFound, ForbidHttpResult>> DeleteClip(
        ClipService clipService,
        ClipsStatements clipsStatements,
        AuthenticatedUser user,
        ClaimsPrincipal principal,
        Guid clipId)
    {
        if (DeviceTokenAuthentication.DeviceId(principal) is not null)
        {
            ClipsStatements.ClipRow? clip = await clipsStatements.GetClipById(clipId);
            if (clip is null || clip.OwnerId != user.Id)
            {
                return TypedResults.NotFound();
            }

            if (clip.VideoStatus != Video.ClipVideoStatus.AwaitingUpload)
            {
                return TypedResults.Forbid();
            }
        }

        bool success = await clipService.DeleteClip(clipId, user.Id);
        if (!success)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok();
    }

    public const int MaxDuplicateHashes = 500;

    public sealed record FindDuplicateVideosRequest(IReadOnlyList<string> Md5Hashes);

    public sealed record FindDuplicateVideosResponse(IReadOnlyList<string> Duplicates);

    public sealed record AddTagRequest(string Tag);

    public sealed record UpdateTitleRequest(string Title);
}

public enum ClipSortOrder
{
    DateDescending,
    DateAscending
}
