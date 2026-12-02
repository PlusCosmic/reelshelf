using Reelshelf.Playlists;
using Xunit;

namespace Reelshelf.Test.Playlists;

public class PlaylistPermissionsTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Sam = Guid.NewGuid();
    private static readonly Guid Robin = Guid.NewGuid();

    [Fact]
    public void ManageAndCollaboratorRemoval_EnforceOwnerCollaboratorAndStrangerRules()
    {
        // Only the owner can manage playlist settings.
        Assert.True(PlaylistPermissions.CanManage(Owner, Owner));
        Assert.False(PlaylistPermissions.CanManage(Owner, Sam));

        // The owner can remove any collaborator, and a collaborator can leave,
        // but neither a collaborator nor a stranger can remove someone else, and nobody removes the owner.
        Assert.True(PlaylistPermissions.CanRemoveCollaborator(Owner, Owner, Sam));
        Assert.True(PlaylistPermissions.CanRemoveCollaborator(Owner, Sam, Sam));
        Assert.False(PlaylistPermissions.CanRemoveCollaborator(Owner, Sam, Robin));
        Assert.False(PlaylistPermissions.CanRemoveCollaborator(Owner, Owner, Owner));
        Assert.False(PlaylistPermissions.CanRemoveCollaborator(Owner, Sam, Owner));
    }
}
