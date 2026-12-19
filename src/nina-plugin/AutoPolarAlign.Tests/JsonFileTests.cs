using AstroCore.Persistence;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// AstroCore's <see cref="JsonFile.TryWrite"/> under a denied rename (item 9). On the imaging PC the
/// atomic rename was intermittently refused with UnauthorizedAccessException — the shape of another
/// process holding the file without FILE_SHARE_DELETE. Here a test-held handle plays that process.
/// Runs in its own temp folder and its own log folder, never the plugin's real files.
/// </summary>
public sealed class JsonFileTests : IDisposable
{
    private readonly string   _appName = $"JsonFileTests-{Guid.NewGuid():N}";
    private readonly JsonFile _files;
    private readonly string   _dir  = Path.Combine(Path.GetTempPath(), $"JsonFileTests-{Guid.NewGuid():N}");
    private readonly string   _path;

    public JsonFileTests()
    {
        _files = new JsonFile(_appName);
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "calibration.json");
        File.WriteAllText(_path, "old");
        // As in real use, the committed file is from an earlier save. Written in the same clock
        // tick as the test's .tmp, the two share a timestamp and ReadCandidates (which wants the
        // .tmp strictly newer) would rightly not prefer it — that made one test flaky.
        File.SetLastWriteTimeUtc(_path, DateTime.UtcNow.AddMinutes(-1));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
        try { Directory.Delete(_files.Dir, recursive: true); } catch { }
    }

    private string PersistenceLog()
    {
        var log = Path.Combine(_files.Dir, "logs", "settings_load_errors.log");
        return File.Exists(log) ? File.ReadAllText(log) : "";
    }

    // Readable and writable by others, but not deletable/renamable over — what an AV scanner or
    // indexer handle typically looks like.
    private FileStream HoldWithoutShareDelete() =>
        new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    [Fact]
    public void Unobstructed_CommitsByRename_AndLogsNothing()
    {
        Assert.True(_files.TryWrite(_path, "new"));

        Assert.Equal("new", File.ReadAllText(_path));
        Assert.False(File.Exists(JsonFile.TmpOf(_path)));
        Assert.Equal("", PersistenceLog());
    }

    [Fact]
    public async Task RenameDeniedBriefly_RetrySucceeds()
    {
        var handle = HoldWithoutShareDelete();
        var release = Task.Delay(120).ContinueWith(_ => handle.Dispose());

        Assert.True(_files.TryWrite(_path, "new"));
        await release;

        Assert.Equal("new", File.ReadAllText(_path));
        Assert.False(File.Exists(JsonFile.TmpOf(_path)));
        Assert.Contains("on rename attempt", PersistenceLog());
    }

    [Fact]
    public void RenameDeniedThroughout_FallsBackToWritingInPlace()
    {
        using (HoldWithoutShareDelete())
        {
            Assert.True(_files.TryWrite(_path, "new"));
        }

        Assert.Equal("new", File.ReadAllText(_path));
        Assert.False(File.Exists(JsonFile.TmpOf(_path)));
        Assert.Contains("by writing in place", PersistenceLog());
    }

    [Fact]
    public void RenameAndWriteBothDenied_ReturnsFalse_TmpLeftForRecovery()
    {
        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))   // blocks writes too
        {
            Assert.False(_files.TryWrite(_path, "new"));
        }

        Assert.Equal("old", File.ReadAllText(_path));
        Assert.Equal("new", File.ReadAllText(JsonFile.TmpOf(_path)));
        Assert.Contains("failed to commit", PersistenceLog());
        Assert.Equal(("new", true), _files.ReadCandidates(_path)[0]);
    }
}
