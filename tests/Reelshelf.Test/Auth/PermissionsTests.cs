using Reelshelf.Auth;
using Xunit;

namespace Reelshelf.Test.Auth;

public class PermissionsTests
{
    private static AuthenticatedUser UserWith(UserRole role) =>
        new(Guid.NewGuid(), "user", null, null, null, true, role, null, []);

    [Fact]
    public void RolePermissions_MatchEveryPermissionConstantForViewerEditorAndAdmin()
    {
        string[] editorPermissions =
        [
            Permissions.ClipsCreate,
            Permissions.ClipsEdit,
            Permissions.ClipsDelete,
            Permissions.PlaylistsManage
        ];
        string[] adminOnlyPermissions =
        [
            Permissions.AdminUsers,
            Permissions.AdminReports,
            Permissions.AdminOps
        ];
        string[] allPermissions = [.. editorPermissions, .. adminOnlyPermissions];

        AuthenticatedUser viewer = UserWith(UserRole.Viewer);
        foreach (string permission in allPermissions)
        {
            Assert.False(viewer.HasPermission(permission), $"Viewer should not have {permission}");
        }

        AuthenticatedUser editor = UserWith(UserRole.Editor);
        foreach (string permission in editorPermissions)
        {
            Assert.True(editor.HasPermission(permission), $"Editor should have {permission}");
        }

        foreach (string permission in adminOnlyPermissions)
        {
            Assert.False(editor.HasPermission(permission), $"Editor should not have {permission}");
        }

        AuthenticatedUser admin = UserWith(UserRole.Admin);
        foreach (string permission in allPermissions)
        {
            Assert.True(admin.HasPermission(permission), $"Admin should have {permission}");
        }

        Assert.True(admin.HasPermission("future.permission"));
    }

    [Fact]
    public void UserRoles_ParseAndTryParse_MatchByNameCaseInsensitivelyAndFallbackToViewer()
    {
        foreach ((string stored, UserRole expected) in new[]
                 {
                     ("Admin", UserRole.Admin),
                     ("editor", UserRole.Editor),
                     ("VIEWER", UserRole.Viewer)
                 })
        {
            Assert.Equal(expected, UserRoles.Parse(stored));
            Assert.Equal(expected, UserRoles.TryParse(stored));
        }

        foreach (string? unknown in new string?[] { "2", "Owner", "", null })
        {
            Assert.Equal(UserRole.Viewer, UserRoles.Parse(unknown));
            Assert.Null(UserRoles.TryParse(unknown));
        }
    }
}
