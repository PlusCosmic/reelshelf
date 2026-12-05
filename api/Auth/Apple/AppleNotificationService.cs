using Reelshelf.AppSessions;
using Reelshelf.Email;
using Reelshelf.Users;

namespace Reelshelf.Auth.Apple;

/// <summary>
/// Acts on Sign in with Apple's server-to-server notifications, which tell Reelshelf when a user stops using Apple
/// with it, deletes their Apple account, or turns their private relay email off or on. Events for an Apple id no
/// account holds are ignored.
/// </summary>
public sealed class AppleNotificationService(
    IAppleAccountStore store,
    AccountLinkingService accountLinking,
    IAccountDeletionRequester accountDeletion,
    IAppSessionRevoker appSessions,
    IEmailSender emailSender,
    IConfiguration configuration,
    ILogger<AppleNotificationService> logger)
{
    public async Task HandleAsync(AppleNotificationEvent notification)
    {
        switch (notification.Type)
        {
            case AppleNotificationEvent.ConsentRevoked:
                await HandleConsentRevoked(notification.Subject);
                break;
            case AppleNotificationEvent.AccountDeleted:
                await HandleAccountDeleted(notification.Subject);
                break;
            case AppleNotificationEvent.EmailDisabled:
                await HandleEmailDisabled(notification.Subject, notification.Email);
                break;
            case AppleNotificationEvent.EmailEnabled:
                logger.LogInformation("Apple re-enabled the relay email of an Apple id; nothing to change");
                break;
            default:
                logger.LogInformation("Ignored an Apple notification of type {Type}", notification.Type);
                break;
        }
    }

    /// <summary>
    /// The user stopped using Apple with Reelshelf, and Apple has revoked its tokens. An account with another sign-in
    /// simply loses Apple. One with only Apple keeps its identity, so signing in with the same Apple id again returns
    /// to it, but drops the dead refresh token and signs its phone apps out, and its owner is told how to get back in.
    /// </summary>
    public async Task HandleConsentRevoked(string appleSubject)
    {
        UserStatements.UserIdentityRow? identity = await store.GetIdentity(AuthProvider.Apple, appleSubject);
        if (identity is null)
        {
            return;
        }

        if (await UnlinkIfNotLast(identity.UserId))
        {
            logger.LogInformation("Unlinked Apple from account {UserId} after its owner stopped using it", identity.UserId);
            return;
        }

        await store.UpdateIdentityTokens(identity.Id, tokens: null);
        int signedOut = await appSessions.RevokeAllForUser(identity.UserId);
        logger.LogInformation(
            "Cleared the Apple tokens of account {UserId} and signed out {AppSessions} app sessions after its owner " +
            "stopped using Apple",
            identity.UserId, signedOut);

        UserStatements.UserRow? user = await store.GetUserById(identity.UserId);
        if (!string.IsNullOrEmpty(user?.Email))
        {
            string settingsUrl = FrontendOrigin() + "/settings";
            await emailSender.SendAsync(AccountEmails.AppleConsentRevoked(user.Email, settingsUrl));
        }
    }

    /// <summary>
    /// The user deleted their Apple account. Apple goes from an account with another sign-in; an account with only
    /// Apple can never be signed in to again, so it is deleted like one its owner deleted.
    /// </summary>
    public async Task HandleAccountDeleted(string appleSubject)
    {
        UserStatements.UserIdentityRow? identity = await store.GetIdentity(AuthProvider.Apple, appleSubject);
        if (identity is null)
        {
            return;
        }

        if (await UnlinkIfNotLast(identity.UserId))
        {
            logger.LogInformation("Unlinked Apple from account {UserId} after its Apple account was deleted",
                identity.UserId);
            return;
        }

        // Apple has already invalidated the token, so there's nothing for the deletion to revoke.
        await store.UpdateIdentityTokens(identity.Id, tokens: null);
        await accountDeletion.Request(identity.UserId, AccountDeletionReason.AppleAccountDeleted);
    }

    /// <summary>
    /// The user stopped forwarding their private relay address. If it is the account email, mail can't reach them
    /// there any more: clearing it makes the app ask for a working one at the next sign-in.
    /// </summary>
    public async Task HandleEmailDisabled(string appleSubject, string? email)
    {
        if (string.IsNullOrEmpty(email))
        {
            return;
        }

        UserStatements.UserIdentityRow? identity = await store.GetIdentity(AuthProvider.Apple, appleSubject);
        if (identity is null)
        {
            return;
        }

        if (await store.ClearUserEmail(identity.UserId, email))
        {
            logger.LogInformation("Cleared the account email of {UserId}: Apple stopped relaying it", identity.UserId);
        }
    }

    /// <summary>Unlinks Apple without revoking (Apple already has); false when Apple is the account's only sign-in.</summary>
    private async Task<bool> UnlinkIfNotLast(Guid userId)
    {
        List<UserStatements.UserIdentityRow> identities = await store.GetIdentitiesForUser(userId);
        if (identities.Count < 2)
        {
            return false;
        }

        // Unlink checks again under the account lock, in case another sign-in went in the meantime.
        return await accountLinking.Unlink(userId, AuthProvider.Apple, revokeProviderToken: false) switch
        {
            UnlinkOutcome.Unlinked or UnlinkOutcome.NotLinked => true,
            _ => false
        };
    }

    private string FrontendOrigin()
    {
        return (configuration["FrontendOrigin"] ?? "").TrimEnd('/');
    }
}

/// <summary>What <see cref="AppleNotificationService"/> reads and changes on accounts.</summary>
public interface IAppleAccountStore
{
    Task<UserStatements.UserRow?> GetUserById(Guid id);
    Task<UserStatements.UserIdentityRow?> GetIdentity(string provider, string providerUserId);
    Task<List<UserStatements.UserIdentityRow>> GetIdentitiesForUser(Guid userId);
    Task UpdateIdentityTokens(Guid identityId, ProviderTokens? tokens);

    /// <summary>Clears the account email if it is <paramref name="email"/>, ignoring case; true when it was.</summary>
    Task<bool> ClearUserEmail(Guid userId, string email);
}
