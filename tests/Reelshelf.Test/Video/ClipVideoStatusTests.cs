using System.Text.Json;
using Reelshelf.Video;
using Xunit;

namespace Reelshelf.Test.Video;

public class ClipVideoStatusTests
{
    [Fact]
    public void DatabaseSpelling_Json_Playable_AndUploaded_MatchEveryStatus()
    {
        foreach (ClipVideoStatus status in Enum.GetValues<ClipVideoStatus>())
        {
            string stored = status.ToDatabase();
            Assert.Equal(status, ClipVideoStatuses.FromDatabase(stored));
            Assert.Equal($"\"{stored}\"", JsonSerializer.Serialize(status));
        }

        Assert.Equal("awaiting_upload", ClipVideoStatus.AwaitingUpload.ToDatabase());
        Assert.Equal("encode_failed", ClipVideoStatus.EncodeFailed.ToDatabase());
        Assert.Throws<InvalidOperationException>(() => ClipVideoStatuses.FromDatabase("unknown"));

        Assert.Equal([ClipVideoStatus.Ready], Enum.GetValues<ClipVideoStatus>().Where(s => s.IsPlayable()));
        Assert.Equal(
            [ClipVideoStatus.Uploaded, ClipVideoStatus.Processing, ClipVideoStatus.Ready],
            Enum.GetValues<ClipVideoStatus>().Where(s => s.IsUploaded()));
    }
}
