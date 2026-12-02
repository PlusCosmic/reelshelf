using Xunit;

namespace Reelshelf.Worker.Test;

public class FfmpegRunnerTests
{
    [Fact]
    public void DescribeExit_NamesTheSignalAProcessDiedOf()
    {
        (int ExitCode, string Expected)[] cases =
        [
            (1, "exited with code 1"),
            (139, "crashed with SIGSEGV (exit code 139)"),
            (137, "was killed with SIGKILL (exit code 137)"),
            (132, "crashed with SIGILL (exit code 132)"),
            (255, "exited with code 255")
        ];

        foreach ((int exitCode, string expected) in cases)
        {
            Assert.StartsWith(expected, FfmpegRunner.DescribeExit(exitCode));
        }
    }

    [Fact]
    public void Command_RunsUnderNice_WhenNicenessIsSet()
    {
        (string fileName, IReadOnlyList<string> args) = FfmpegRunner.Command("ffmpeg", ["-i", "x"], 10);
        Assert.Equal("nice", fileName);
        Assert.Equal(["-n", "10", "ffmpeg", "-i", "x"], args);

        (fileName, args) = FfmpegRunner.Command("ffmpeg", ["-i", "x"], 0);
        Assert.Equal("ffmpeg", fileName);
        Assert.Equal(["-i", "x"], args);
    }
}
