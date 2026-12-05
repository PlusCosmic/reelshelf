using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.AppSessions;
using Reelshelf.Auth.Apple;
using Reelshelf.Email;
using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Auth.Apple;

public class AppleNotificationServiceTests
{
    private const string AppleSub = "001234.abcdef.0987";

    [Fact]
    public async Task ConsentRevoked_WithAnotherSignIn_UnlinksAppleWithoutRevokingAgain()
    {
        Harness test = new();
        Guid user = test.AddUser("harry@example.com", (AuthProvider.Discord, "1001"), (AuthProvider.Apple, AppleSub));

        await test.Service.HandleAsync(new AppleNotificationEvent(AppleNotificationEvent.ConsentRevoked, AppleSub, null, false));

        Assert.Equal([AuthProvider.Discord], test.Store.Identities.Values.Where(i => i.UserId == user).Select(i => i.Provider));
        Assert.Empty(test.Store.QueuedRevocations);
        Assert.Empty(test.Sender.Sent);
        Assert.Empty(test.Deletion.Requests);
        Assert.Empty(test.AppSessions.RevokedFor);
    }

    [Fact]
    public async Task ConsentRevoked_AsTheOnlySignIn_KeepsTheIdentity_DropsItsToken_AndTellsTheOwner()
    {
        Harness test = new();
        Guid user = test.AddUser("harry@example.com", (AuthProvider.Apple, AppleSub));
        Guid identity = test.Store.Identities.Values.Single().Id;

        await test.Service.HandleAsync(new AppleNotificationEvent(AppleNotificationEvent.ConsentRevoked, AppleSub, null, false));

        Assert.Equal(identity, Assert.Single(test.Store.Identities.Values).Id);
        Assert.Equal([identity], test.Store.ClearedTokens);
        EmailMessage message = Assert.Single(test.Sender.Sent);
        Assert.Equal("harry@example.com", message.To);
        Assert.Contains("Sign in with Apple", message.Subject);
        Assert.Contains("https://reelshelf.example/settings", message.Text);
        Assert.Empty(test.Deletion.Requests);
        Assert.Equal(user, test.Store.Identities[identity].UserId);
        // Its phone apps are signed out: Apple no longer vouches for the person holding them.
        Assert.Equal([user], test.AppSessions.RevokedFor);

        // Without an account email there's no one to tell.
        Harness noEmail = new();
        noEmail.AddUser(null, (AuthProvider.Apple, AppleSub));
        await noEmail.Service.HandleConsentRevoked(AppleSub);
        Assert.Single(noEmail.Store.ClearedTokens);
        Assert.Empty(noEmail.Sender.Sent);
    }

    [Fact]
    public async Task AccountDeleted_WithAnotherSignIn_UnlinksApple_AndDeletesNothing()
    {
        Harness test = new();
        Guid user = test.AddUser("harry@example.com", (AuthProvider.Apple, AppleSub), (AuthProvider.Twitch, "2002"));

        await test.Service.HandleAsync(new AppleNotificationEvent(AppleNotificationEvent.AccountDeleted, AppleSub, null, false));

        Assert.Equal([AuthProvider.Twitch], test.Store.Identities.Values.Where(i => i.UserId == user).Select(i => i.Provider));
        Assert.Empty(test.Store.QueuedRevocations);
        Assert.Empty(test.Deletion.Requests);
    }

    [Fact]
    public async Task AccountDeleted_AsTheOnlySignIn_DeletesTheAccountForAppleWithoutRevokingTheDeadToken()
    {
        Harness test = new();
        Guid user = test.AddUser("abc@privaterelay.appleid.com", (AuthProvider.Apple, AppleSub));

        await test.Service.HandleAsync(new AppleNotificationEvent(AppleNotificationEvent.AccountDeleted, AppleSub, null, false));

        Assert.Equal([(user, AccountDeletionReason.AppleAccountDeleted)], test.Deletion.Requests);
        Assert.Equal([test.Store.Identities.Values.Single().Id], test.Store.ClearedTokens);
        Assert.Empty(test.Sender.Sent);
    }

    [Fact]
    public async Task EmailDisabled_ClearsTheAccountEmailOnlyWhenItIsTheDisabledAddress()
    {
        Harness test = new();
        Guid relay = test.AddUser("ABC@privaterelay.appleid.com", (AuthProvider.Apple, AppleSub));
        Guid own = test.AddUser("harry@example.com", (AuthProvider.Apple, "other-sub"));

        await test.Service.HandleAsync(new AppleNotificationEvent(AppleNotificationEvent.EmailDisabled, AppleSub,
            "abc@privaterelay.appleid.com", true));
        await test.Service.HandleAsync(new AppleNotificationEvent(AppleNotificationEvent.EmailDisabled, "other-sub",
            "xyz@privaterelay.appleid.com", true));

        Assert.Null(test.Store.Users[relay].Email);
        Assert.Equal("harry@example.com", test.Store.Users[own].Email);
    }

    [Fact]
    public async Task EmailEnabled_AndEventsForUnknownAppleIds_ChangeNothing()
    {
        Harness test = new();
        Guid user = test.AddUser("abc@privaterelay.appleid.com", (AuthProvider.Apple, AppleSub));

        await test.Service.HandleAsync(new AppleNotificationEvent(AppleNotificationEvent.EmailEnabled, AppleSub,
            "abc@privaterelay.appleid.com", true));
        foreach (string type in new[] { AppleNotificationEvent.ConsentRevoked, AppleNotificationEvent.AccountDeleted, AppleNotificationEvent.EmailDisabled })
        {
            await test.Service.HandleAsync(new AppleNotificationEvent(type, "unknown-sub", "abc@privaterelay.appleid.com", true));
        }

        Assert.Equal("abc@privaterelay.appleid.com", test.Store.Users[user].Email);
        Assert.Single(test.Store.Identities);
        Assert.Empty(test.Store.ClearedTokens);
        Assert.Empty(test.Deletion.Requests);
        Assert.Empty(test.Sender.Sent);
    }

    private sealed class Harness
    {
        public Harness()
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["FrontendOrigin"] = "https://reelshelf.example/" })
                .Build();
            Service = new AppleNotificationService(Store, new AccountLinkingService(Store), Deletion, AppSessions, Sender,
                configuration, NullLogger<AppleNotificationService>.Instance);
        }

        public FakeStore Store { get; } = new();
        public FakeDeletion Deletion { get; } = new();
        public FakeAppSessions AppSessions { get; } = new();
        public FakeSender Sender { get; } = new();
        public AppleNotificationService Service { get; }

        public Guid AddUser(string? email, params (string Provider, string ProviderUserId)[] identities)
        {
            UserStatements.UserRow user = new() { Id = Guid.NewGuid(), Username = "harry", Email = email };
            Store.Users[user.Id] = user;
            DateTimeOffset linkedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            foreach ((string provider, string providerUserId) in identities)
            {
                linkedAt = linkedAt.AddDays(1);
                UserStatements.UserIdentityRow row = new()
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    Provider = provider,
                    ProviderUserId = providerUserId,
                    Username = providerUserId,
                    LinkedAt = linkedAt
                };
                Store.Identities[row.Id] = row;
            }

            return user.Id;
        }
    }

    private sealed class FakeStore : IUserIdentityStore, IAppleAccountStore
    {
        public Dictionary<Guid, UserStatements.UserRow> Users { get; } = [];
        public Dictionary<Guid, UserStatements.UserIdentityRow> Identities { get; } = [];
        public List<Guid> ClearedTokens { get; } = [];
        public List<Guid> QueuedRevocations { get; } = [];

        public Task<UserStatements.UserRow?> GetUserById(Guid id) => Task.FromResult(Users.GetValueOrDefault(id));

        public Task<UserStatements.UserIdentityRow?> GetIdentity(string provider, string providerUserId) =>
            Task.FromResult(Identities.Values.FirstOrDefault(i => i.Provider == provider && i.ProviderUserId == providerUserId));

        public Task<List<UserStatements.UserIdentityRow>> GetIdentitiesForUser(Guid userId) =>
            Task.FromResult(Identities.Values.Where(i => i.UserId == userId).OrderBy(i => i.LinkedAt).ToList());

        public Task UpdateIdentityTokens(Guid identityId, ProviderTokens? tokens)
        {
            Assert.Null(tokens);
            ClearedTokens.Add(identityId);
            return Task.CompletedTask;
        }

        public Task<bool> ClearUserEmail(Guid userId, string email)
        {
            UserStatements.UserRow user = Users[userId];
            if (!string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(false);
            }

            user.Email = null;
            return Task.FromResult(true);
        }

        public Task<IAccountScope> LockAccount(Guid userId) => Task.FromResult<IAccountScope>(new Scope());

        public Task DeleteIdentity(Guid identityId)
        {
            Identities.Remove(identityId);
            return Task.CompletedTask;
        }

        public Task<bool> QueueTokenRevocation(Guid identityId)
        {
            QueuedRevocations.Add(identityId);
            return Task.FromResult(true);
        }

        public Task UpdateUserProfile(Guid userId, string provider, string? username, string? globalName, string? avatarUrl) =>
            Task.CompletedTask;

        public Task<UserStatements.UserRow?> CreateUserWithIdentity(ExternalIdentity identity, string accountUsername) =>
            throw new NotSupportedException();

        public Task<UserStatements.UserIdentityRow?> LinkIdentity(Guid userId, ExternalIdentity identity) =>
            throw new NotSupportedException();

        public Task UpdateIdentityProfile(Guid identityId, ExternalIdentity identity) => throw new NotSupportedException();

        private sealed class Scope : IAccountScope
        {
            public Task CommitAsync() => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAppSessions : IAppSessionRevoker
    {
        public List<Guid> RevokedFor { get; } = [];

        public Task<int> RevokeAllForUser(Guid userId)
        {
            RevokedFor.Add(userId);
            return Task.FromResult(1);
        }
    }

    private sealed class FakeDeletion : IAccountDeletionRequester
    {
        public List<(Guid, AccountDeletionReason)> Requests { get; } = [];

        public Task Request(Guid userId, AccountDeletionReason reason = AccountDeletionReason.OwnerRequested)
        {
            Requests.Add((userId, reason));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
