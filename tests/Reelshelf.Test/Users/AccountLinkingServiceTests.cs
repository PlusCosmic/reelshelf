using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Users;

public class AccountLinkingServiceTests
{
    private static readonly ExternalIdentity DiscordHarry =
        new(AuthProvider.Discord, "1001", "harry", "Harry", "https://cdn.discordapp.com/avatars/1001/abc", "harry@example.com");

    private static readonly ExternalIdentity TwitchHarry =
        new(AuthProvider.Twitch, "2002", "harry_tv", "HarryTV", "https://static-cdn.jtvnw.net/harry.png", "harry@twitch.example");

    private static readonly ExternalIdentity GoogleHarry =
        new(AuthProvider.Google, "3003", "harry@gmail.example", "Harry Smith", "https://lh3.googleusercontent.com/a/harry", "harry@gmail.example");

    [Fact]
    public async Task SignIn_CreatesAccount_RefreshesPrimaryProfile_AndLeavesSecondaryAlone()
    {
        FakeStore store = new();
        AccountLinkingService service = new(store);

        SignInOutcome created = await service.SignIn(DiscordHarry);
        Assert.True(created.Created);
        Assert.Equal(("harry", "Harry", DiscordHarry.AvatarUrl, (string?)null),
            (created.User.Username, created.User.GlobalName, created.User.AvatarUrl, created.User.Email));
        Assert.Equal("harry@example.com", Assert.Single(store.Identities.Values).Email);

        // Signing in with the primary identity refreshes account and identity profiles and commits.
        SignInOutcome refreshed = await service.SignIn(DiscordHarry with
        {
            Username = "harry2", DisplayName = "Harry II", AvatarUrl = null
        });
        Assert.False(refreshed.Created);
        Assert.Equal(created.User.Id, refreshed.User.Id);
        Assert.Equal(("harry2", "Harry II", (string?)null),
            (refreshed.User.Username, refreshed.User.GlobalName, refreshed.User.AvatarUrl));
        Assert.Equal(1, store.Commits);

        // Signing in with a secondary identity updates only that identity's own profile.
        Assert.Equal(LinkOutcome.Linked, await service.Link(created.User.Id, TwitchHarry));
        SignInOutcome viaTwitch = await service.SignIn(TwitchHarry with { Username = "harry_live" });
        Assert.Equal(created.User.Id, viaTwitch.User.Id);
        Assert.Equal("harry2", viaTwitch.User.Username);
        Assert.Equal("harry_live", store.Identities.Values.Single(i => i.Provider == AuthProvider.Twitch).Username);
        Assert.Equal(3, store.Commits);
    }

    [Fact]
    public async Task SignIn_WithGoogleOrChosenUsername_NeverOverwritesAccountUsername()
    {
        // Google starts with a suggested username (not the email) and never overwrites it on later sign-ins.
        FakeStore googleStore = new();
        AccountLinkingService googleService = new(googleStore);
        SignInOutcome googleCreated = await googleService.SignIn(GoogleHarry);
        Assert.True(googleCreated.Created);
        Assert.Equal("harrysmith", googleCreated.User.Username);
        Assert.Equal("harry@gmail.example", Assert.Single(googleStore.Identities.Values).Username);

        googleStore.Users[googleCreated.User.Id].Username = "harry";
        SignInOutcome googleAgain = await googleService.SignIn(GoogleHarry with { DisplayName = "Harry S" });
        Assert.Equal(("harry", "Harry S"), (googleAgain.User.Username, googleAgain.User.GlobalName));

        // Once the owner has chosen a username, even a primary Discord sign-in leaves it alone.
        FakeStore chosenStore = new();
        AccountLinkingService chosenService = new(chosenStore);
        SignInOutcome discordCreated = await chosenService.SignIn(DiscordHarry);
        chosenStore.Users[discordCreated.User.Id].Username = "chosen";
        chosenStore.Users[discordCreated.User.Id].UsernameChosenAt = DateTimeOffset.UtcNow;

        SignInOutcome discordAgain =
            await chosenService.SignIn(DiscordHarry with { Username = "harry2", DisplayName = "Harry II" });
        Assert.Equal(("chosen", "Harry II"), (discordAgain.User.Username, discordAgain.User.GlobalName));
    }

    [Fact]
    public async Task SignIn_WhenIdentityIsUnlinkedBeforeTheLock_CreatesAFreshAccountWithoutCommittingOldScope()
    {
        FakeStore store = new();
        AccountLinkingService service = new(store);
        SignInOutcome harry = await service.SignIn(DiscordHarry);
        await service.Link(harry.User.Id, TwitchHarry);
        int commitsBefore = store.Commits;

        store.OnLockAccount = () =>
        {
            Guid discordId = store.Identities.Values.Single(i => i.Provider == AuthProvider.Discord).Id;
            store.Identities.Remove(discordId);
            store.OnLockAccount = null;
        };

        SignInOutcome outcome = await service.SignIn(DiscordHarry);

        Assert.True(outcome.Created);
        Assert.NotEqual(harry.User.Id, outcome.User.Id);
        Assert.Equal(outcome.User.Id, store.Identities.Values.Single(i => i.Provider == AuthProvider.Discord).UserId);
        Assert.Equal(commitsBefore, store.Commits);
    }

    [Fact]
    public async Task SignIn_LosingTheRaceToCreateTheSameIdentity_SignsIntoTheWinner()
    {
        FakeStore store = new();
        AccountLinkingService service = new(store);
        SignInOutcome winner = await service.SignIn(DiscordHarry);

        store.HideFromLookup = DiscordHarry;
        SignInOutcome loser = await service.SignIn(DiscordHarry);

        Assert.False(loser.Created);
        Assert.Equal(winner.User.Id, loser.User.Id);
        Assert.Single(store.Users);
        Assert.Equal(1, store.Commits);
    }

    [Fact]
    public async Task SignIn_AfterThreeFailedRetryAttempts_ThrowsInvalidOperationException()
    {
        FakeStore store = new() { AlwaysFailCreate = true };
        AccountLinkingService service = new(store);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SignIn(DiscordHarry));
        Assert.Equal(3, store.CreateAttempts);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task Link_LinksNewIdentity_AndRefreshesProfileWhenAlreadyLinked()
    {
        FakeStore store = new();
        AccountLinkingService service = new(store);
        SignInOutcome harry = await service.SignIn(DiscordHarry);

        Assert.Equal(LinkOutcome.Linked, await service.Link(harry.User.Id, TwitchHarry));
        Assert.Equal(1, store.Commits);

        // Re-linking the same identity returns AlreadyLinked, refreshes its stored profile, and commits.
        Assert.Equal(LinkOutcome.AlreadyLinked,
            await service.Link(harry.User.Id, TwitchHarry with { Username = "harry_renamed", DisplayName = "Harry New" }));
        Assert.Equal(2, store.Commits);
        Assert.Equal(2, store.Identities.Count);
        UserStatements.UserIdentityRow twitch = store.Identities.Values.Single(i => i.Provider == AuthProvider.Twitch);
        Assert.Equal(("harry_renamed", "Harry New"), (twitch.Username, twitch.DisplayName));
    }

    [Fact]
    public async Task Link_RefusesAnotherAccountsIdentityRaceOrDuplicateProvider_WithoutCommitting()
    {
        FakeStore store = new();
        AccountLinkingService service = new(store);
        SignInOutcome harry = await service.SignIn(DiscordHarry);
        SignInOutcome other = await service.SignIn(TwitchHarry);

        Assert.Equal(LinkOutcome.LinkedToAnotherAccount, await service.Link(harry.User.Id, TwitchHarry));
        Assert.Equal(other.User.Id, store.Identities.Values.Single(i => i.Provider == AuthProvider.Twitch).UserId);

        store.HideFromLookup = TwitchHarry;
        Assert.Equal(LinkOutcome.LinkedToAnotherAccount, await service.Link(harry.User.Id, TwitchHarry));

        Assert.Equal(LinkOutcome.ProviderAlreadyLinked,
            await service.Link(harry.User.Id, DiscordHarry with { ProviderUserId = "1002" }));

        Assert.Equal(0, store.Commits);
        Assert.Equal(2, store.Identities.Count);
    }

    [Fact]
    public async Task Unlink_RefusesLastOrMissingWithoutCommitting_AndUnlinksSecondaryLeavingPrimaryIntact()
    {
        FakeStore store = new();
        AccountLinkingService service = new(store);
        SignInOutcome harry = await service.SignIn(DiscordHarry);

        Assert.Equal(UnlinkOutcome.LastIdentity, await service.Unlink(harry.User.Id, AuthProvider.Discord));
        Assert.Equal(UnlinkOutcome.NotLinked, await service.Unlink(harry.User.Id, AuthProvider.Twitch));
        Assert.Equal(0, store.Commits);

        // Link Twitch as secondary and unlink it: primary Discord stays intact and the unlink commits.
        await service.Link(harry.User.Id, TwitchHarry);
        int commitsBefore = store.Commits;

        Assert.Equal(UnlinkOutcome.Unlinked, await service.Unlink(harry.User.Id, AuthProvider.Twitch));

        Assert.Equal(commitsBefore + 1, store.Commits);
        LinkedIdentity remaining = Assert.Single(await service.GetLinkedIdentities(harry.User.Id));
        Assert.Equal((AuthProvider.Discord, true), (remaining.Provider, remaining.IsPrimary));
        Assert.Equal(("harry", "Harry"), (store.Users[harry.User.Id].Username, store.Users[harry.User.Id].GlobalName));
    }

    [Fact]
    public async Task Unlink_PrimaryIdentity_PromotesNext_AndPreservesUsernameWhenPromotingGoogle()
    {
        // Promoting Twitch copies Twitch's username and display name.
        FakeStore twitchStore = new();
        AccountLinkingService twitchService = new(twitchStore);
        SignInOutcome harry = await twitchService.SignIn(DiscordHarry);
        await twitchService.Link(harry.User.Id, TwitchHarry);

        Assert.Equal(UnlinkOutcome.Unlinked, await twitchService.Unlink(harry.User.Id, AuthProvider.Discord));
        Assert.Equal(2, twitchStore.Commits);
        Assert.Equal(("harry_tv", "HarryTV"),
            (twitchStore.Users[harry.User.Id].Username, twitchStore.Users[harry.User.Id].GlobalName));
        Assert.True(Assert.Single(await twitchService.GetLinkedIdentities(harry.User.Id)).IsPrimary);

        // Promoting Google updates display name but keeps the account's existing username.
        FakeStore googleStore = new();
        AccountLinkingService googleService = new(googleStore);
        SignInOutcome harryGoogle = await googleService.SignIn(DiscordHarry);
        await googleService.Link(harryGoogle.User.Id, GoogleHarry);

        Assert.Equal(UnlinkOutcome.Unlinked, await googleService.Unlink(harryGoogle.User.Id, AuthProvider.Discord));
        Assert.Equal(2, googleStore.Commits);
        Assert.Equal(("harry", "Harry Smith"),
            (googleStore.Users[harryGoogle.User.Id].Username, googleStore.Users[harryGoogle.User.Id].GlobalName));
    }

    private static readonly ExternalIdentity AppleHarry = new(AuthProvider.Apple, "000123.abc.4567", "harry@privaterelay.appleid.com",
        "Harry Smith", AvatarUrl: null, "harry@privaterelay.appleid.com");

    [Fact]
    public async Task SignIn_WithApple_SuggestsUsername_AndRepeatSignInWithoutNameOrEmailKeepsTheStoredProfile()
    {
        FakeStore store = new();
        AccountLinkingService service = new(store);

        SignInOutcome created = await service.SignIn(AppleHarry);
        Assert.True(created.Created);
        Assert.Equal(("harrysmith", "Harry Smith"), (created.User.Username, created.User.GlobalName));

        // Apple sends the name only on the first authorisation, and the email only while the user shares it.
        SignInOutcome again = await service.SignIn(AppleHarry with
        {
            Username = AppleHarry.ProviderUserId, DisplayName = null, Email = null
        });
        Assert.Equal(created.User.Id, again.User.Id);
        Assert.Equal("Harry Smith", again.User.GlobalName);
        UserStatements.UserIdentityRow identity = Assert.Single(store.Identities.Values);
        Assert.Equal(("harry@privaterelay.appleid.com", "Harry Smith", "harry@privaterelay.appleid.com"),
            (identity.Username, identity.DisplayName, identity.Email));

        // Discord keeps overwriting with what it sends, including nothing.
        SignInOutcome discord = await service.SignIn(DiscordHarry);
        await service.SignIn(DiscordHarry with { DisplayName = null });
        Assert.Null(store.Users[discord.User.Id].GlobalName);
    }

    [Fact]
    public async Task Unlink_Apple_QueuesItsTokenForRevocationUnderTheLock_UnlessAppleAlreadyRevokedIt()
    {
        FakeStore store = new();
        TokenRevocationSignal signal = new();
        AccountLinkingService service = new(store, signal);
        SignInOutcome harry = await service.SignIn(DiscordHarry);

        Assert.Equal(LinkOutcome.Linked, await service.Link(harry.User.Id, AppleHarry));
        Guid appleId = store.Identities.Values.Single(i => i.Provider == AuthProvider.Apple).Id;
        store.WithRefreshToken.Add(appleId);

        Assert.Equal(UnlinkOutcome.Unlinked, await service.Unlink(harry.User.Id, AuthProvider.Apple));
        Assert.Equal([appleId], store.QueuedRevocations);
        Assert.True(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        // Apple's own notification: its token is already dead, so nothing is queued.
        await service.Link(harry.User.Id, AppleHarry);
        Guid relinked = store.Identities.Values.Single(i => i.Provider == AuthProvider.Apple).Id;
        store.WithRefreshToken.Add(relinked);
        Assert.Equal(UnlinkOutcome.Unlinked,
            await service.Unlink(harry.User.Id, AuthProvider.Apple, revokeProviderToken: false));
        Assert.Equal([appleId], store.QueuedRevocations);
        Assert.False(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        // Other providers have nothing to revoke.
        await service.Link(harry.User.Id, TwitchHarry);
        Assert.Equal(UnlinkOutcome.Unlinked, await service.Unlink(harry.User.Id, AuthProvider.Twitch));
        Assert.Equal([appleId], store.QueuedRevocations);
    }

    private sealed class FakeStore : IUserIdentityStore
    {
        private DateTimeOffset _clock = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);

        public ExternalIdentity? HideFromLookup { get; set; }
        public bool AlwaysFailCreate { get; set; }
        public int CreateAttempts { get; private set; }
        public int Commits { get; private set; }

        public Dictionary<Guid, UserStatements.UserRow> Users { get; } = [];
        public Dictionary<Guid, UserStatements.UserIdentityRow> Identities { get; } = [];

        public Task<UserStatements.UserRow?> GetUserById(Guid id) => Task.FromResult(Users.GetValueOrDefault(id));

        public Task<UserStatements.UserIdentityRow?> GetIdentity(string provider, string providerUserId)
        {
            if (HideFromLookup is { } hidden && hidden.Provider == provider && hidden.ProviderUserId == providerUserId)
            {
                HideFromLookup = null;
                return Task.FromResult<UserStatements.UserIdentityRow?>(null);
            }

            return Task.FromResult(Identities.Values.FirstOrDefault(i =>
                i.Provider == provider && i.ProviderUserId == providerUserId));
        }

        public Task<List<UserStatements.UserIdentityRow>> GetIdentitiesForUser(Guid userId) =>
            Task.FromResult(Identities.Values
                .Where(i => i.UserId == userId)
                .OrderBy(i => i.LinkedAt)
                .ThenBy(i => i.Id)
                .ToList());

        public Task<UserStatements.UserRow?> CreateUserWithIdentity(ExternalIdentity identity, string accountUsername)
        {
            CreateAttempts++;
            if (_activeScopes > 0)
            {
                throw new InvalidOperationException("CreateUserWithIdentity started inside an account lock");
            }

            if (AlwaysFailCreate ||
                Identities.Values.Any(i => i.Provider == identity.Provider && i.ProviderUserId == identity.ProviderUserId))
            {
                return Task.FromResult<UserStatements.UserRow?>(null);
            }

            UserStatements.UserRow user = new()
            {
                Id = Guid.NewGuid(),
                Username = accountUsername,
                GlobalName = identity.DisplayName,
                AvatarUrl = identity.AvatarUrl
            };
            Users[user.Id] = user;
            Insert(user.Id, identity);
            return Task.FromResult<UserStatements.UserRow?>(user);
        }

        public Task<UserStatements.UserIdentityRow?> LinkIdentity(Guid userId, ExternalIdentity identity)
        {
            bool duplicate = Identities.Values.Any(i =>
                i.Provider == identity.Provider && i.ProviderUserId == identity.ProviderUserId);
            return Task.FromResult<UserStatements.UserIdentityRow?>(duplicate ? null : Insert(userId, identity));
        }

        public Action? OnLockAccount { get; set; }

        private int _activeScopes;

        public Task<IAccountScope> LockAccount(Guid userId)
        {
            _activeScopes++;
            OnLockAccount?.Invoke();
            return Task.FromResult<IAccountScope>(new FakeScope(this));
        }

        private sealed class FakeScope(FakeStore owner) : IAccountScope
        {
            public Task CommitAsync()
            {
                owner.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                owner._activeScopes--;
                return ValueTask.CompletedTask;
            }
        }

        // Mirrors UserStatements: providers that send their profile once keep stored values a sign-in leaves out.
        public Task UpdateIdentityProfile(Guid identityId, ExternalIdentity identity)
        {
            UserStatements.UserIdentityRow row = Identities[identityId];
            bool keep = AuthProvider.KeepsMissingProfile(identity.Provider);
            row.Username = keep && identity.Email is null ? row.Username : identity.Username;
            row.DisplayName = keep ? identity.DisplayName ?? row.DisplayName : identity.DisplayName;
            row.AvatarUrl = keep ? identity.AvatarUrl ?? row.AvatarUrl : identity.AvatarUrl;
            row.Email = keep ? identity.Email ?? row.Email : identity.Email;
            return Task.CompletedTask;
        }

        public Task UpdateUserProfile(Guid userId, string provider, string? username, string? globalName, string? avatarUrl)
        {
            UserStatements.UserRow user = Users[userId];
            if (username is not null && user.UsernameChosenAt is null)
            {
                user.Username = username;
            }

            bool keep = AuthProvider.KeepsMissingProfile(provider);
            user.GlobalName = keep ? globalName ?? user.GlobalName : globalName;
            user.AvatarUrl = keep ? avatarUrl ?? user.AvatarUrl : avatarUrl;
            return Task.CompletedTask;
        }

        public Task DeleteIdentity(Guid identityId)
        {
            Identities.Remove(identityId);
            return Task.CompletedTask;
        }

        /// <summary>Identities whose stored Apple token was queued for revocation, in order.</summary>
        public List<Guid> QueuedRevocations { get; } = [];

        /// <summary>Identities holding a stored provider refresh token.</summary>
        public HashSet<Guid> WithRefreshToken { get; } = [];

        public Task<bool> QueueTokenRevocation(Guid identityId)
        {
            if (_activeScopes == 0)
            {
                throw new InvalidOperationException("QueueTokenRevocation ran outside the account lock");
            }

            bool queued = Identities.TryGetValue(identityId, out UserStatements.UserIdentityRow? row) &&
                          row.Provider == AuthProvider.Apple && WithRefreshToken.Contains(identityId);
            if (queued)
            {
                QueuedRevocations.Add(identityId);
            }

            return Task.FromResult(queued);
        }

        private UserStatements.UserIdentityRow Insert(Guid userId, ExternalIdentity identity)
        {
            if (Identities.Values.Any(i => i.Provider == identity.Provider && i.ProviderUserId == identity.ProviderUserId))
            {
                throw new InvalidOperationException("duplicate identity");
            }

            _clock = _clock.AddMinutes(1);
            UserStatements.UserIdentityRow row = new()
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Provider = identity.Provider,
                ProviderUserId = identity.ProviderUserId,
                Username = identity.Username,
                DisplayName = identity.DisplayName,
                AvatarUrl = identity.AvatarUrl,
                Email = identity.Email,
                LinkedAt = _clock
            };
            Identities[row.Id] = row;
            return row;
        }
    }
}
