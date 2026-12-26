using Reelshelf.Auth;
using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Auth;

public class AuthenticatedUserTests
{
    [Theory]
    [InlineData(AuthProvider.Discord)]
    [InlineData(AuthProvider.Twitch)]
    [InlineData(AuthProvider.Google)]
    [InlineData(AuthProvider.Apple)]
    public void NewAccount_ConfirmsItsUsername_WhateverItSignedUpWith(string provider)
    {
        AuthenticatedUser user = User(provider, email: null, usernameChosen: false);

        Assert.True(user.NeedsUsername);
        Assert.True(user.CanSetUsername);
    }

    [Theory]
    [InlineData(AuthProvider.Discord)]
    [InlineData(AuthProvider.Twitch)]
    [InlineData(AuthProvider.Google)]
    [InlineData(AuthProvider.Apple)]
    public void ChosenUsername_IsNotAskedForAgain_AndStaysTheOwnersToChange(string provider)
    {
        foreach (string? email in new[] { null, "ash@example.com" })
        {
            AuthenticatedUser user = User(provider, email, usernameChosen: true);

            Assert.False(user.NeedsUsername);
            Assert.True(user.CanSetUsername);
        }
    }

    [Theory]
    [InlineData(AuthProvider.Discord, false)]
    [InlineData(AuthProvider.Twitch, false)]
    [InlineData(AuthProvider.Google, true)]
    [InlineData(AuthProvider.Apple, true)]
    public void AccountAlreadySetUp_IsAskedOnlyWhenItsProviderHasNoUsernames(string provider, bool asked)
    {
        AuthenticatedUser user = User(provider, "ash@example.com", usernameChosen: false);

        Assert.Equal(asked, user.NeedsUsername);
        Assert.Equal(asked, user.CanSetUsername);
    }

    private static AuthenticatedUser User(string provider, string? email, bool usernameChosen)
    {
        return new AuthenticatedUser(Guid.NewGuid(), "ash", null, null, email, usernameChosen, UserRole.Viewer, null,
            [new UserIdentityRef(provider, "1001")]);
    }
}
