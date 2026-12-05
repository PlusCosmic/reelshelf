using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Reelshelf.Auth.Apple;

public static class AppleNotificationEndpoints
{
    /// <summary>
    /// <c>POST /auth/apple/notifications</c>, Sign in with Apple's server-to-server notification endpoint. Apple signs
    /// each delivery; the signature is the only authentication, so the endpoint stays out of the OpenAPI document and
    /// the generated client.
    /// </summary>
    public static void MapAppleNotifications(this RouteGroupBuilder group)
    {
        group.MapPost("apple/notifications", Receive)
            .WithName("AppleNotifications")
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    private static async Task<Results<Ok, BadRequest, NotFound>> Receive(
        HttpRequest request,
        AppleAuthService apple,
        AppleNotificationService notifications,
        ILogger<AppleNotificationService> logger,
        CancellationToken cancellationToken)
    {
        if (!apple.IsEnabled)
        {
            return TypedResults.NotFound();
        }

        string? payload = await ReadPayload(request, cancellationToken);
        if (string.IsNullOrEmpty(payload))
        {
            return TypedResults.BadRequest();
        }

        AppleNotificationEvent notification;
        try
        {
            notification = await apple.ValidateNotificationAsync(payload, cancellationToken);
        }
        catch (AppleAuthException ex)
        {
            logger.LogWarning(ex, "Rejected an Apple notification");
            return TypedResults.BadRequest();
        }

        await notifications.HandleAsync(notification);
        return TypedResults.Ok();
    }

    /// <summary>The signed JWT from Apple's <c>{"payload": "..."}</c> body.</summary>
    private static async Task<string?> ReadPayload(HttpRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument body = await JsonDocument.ParseAsync(request.Body, cancellationToken: cancellationToken);
            return body.RootElement.ValueKind == JsonValueKind.Object &&
                   body.RootElement.TryGetProperty("payload", out JsonElement payload) &&
                   payload.ValueKind == JsonValueKind.String
                ? payload.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
