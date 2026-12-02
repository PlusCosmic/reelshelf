using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Users;

public class ColorSchemesTests
{
    [Fact]
    public void TryNormalizeAndFromStored_HandleAllSchemesAndFallbackToDefault()
    {
        foreach (string scheme in ColorSchemes.All)
        {
            Assert.True(ColorSchemes.TryNormalize(scheme, out string normalized));
            Assert.Equal(scheme, normalized);
            Assert.Equal(scheme, ColorSchemes.FromStored(scheme));
        }

        foreach ((string input, string expected) in new[]
                 {
                     ("Oxblood", "oxblood"),
                     (" ink ", "ink"),
                     ("WALNUT", "walnut"),
                     ("graphite", "graphite")
                 })
        {
            Assert.True(ColorSchemes.TryNormalize(input, out string normalized));
            Assert.Equal(expected, normalized);
        }

        foreach (string? invalid in new string?[] { null, "", "green", "stacks; drop table", "retired" })
        {
            Assert.False(ColorSchemes.TryNormalize(invalid, out _));
            Assert.Equal(ColorSchemes.Default, ColorSchemes.FromStored(invalid));
        }
    }

    [Fact]
    public void Migration_AllowsEveryScheme()
    {
        string migration = File.ReadAllText(Path.Combine(RepositoryRoot(), "migrations", "db", "migrations",
            "V65__app_user_color_scheme.sql"));
        foreach (string scheme in ColorSchemes.All)
        {
            Assert.Contains($"'{scheme}'", migration);
        }
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Reelshelf.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Reelshelf.sln not found");
    }
}
