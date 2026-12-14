using System;
using System.IO;
using Tiisu.App.Runtime;
using Xunit;

namespace Tiisu.App.Tests;

public sealed class SaveStoreTests
{
    [Fact]
    public void Slots_AreIndependent()
    {
        string dir = TempDir();
        try
        {
            using var store = new SaveStore(dir) { Enabled = true };
            store.Slot = 1;
            store.SaveNow(new SaveState { InProgress = true, ModeTarget = 1, Version = SemanticVersion(), HandNumber = 1 });
            store.Slot = 2;
            store.SaveNow(new SaveState { InProgress = true, ModeTarget = 4, Version = SemanticVersion(), HandNumber = 1 });

            store.Slot = 1;
            Assert.Equal(1, store.Load()!.ModeTarget);
            store.Slot = 2;
            Assert.Equal(4, store.Load()!.ModeTarget);
            Assert.True(File.Exists(Path.Combine(dir, "saves", "slot2.json")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void VersionMismatch_RejectsSave()
    {
        string dir = TempDir();
        try
        {
            using var store = new SaveStore(dir) { Enabled = true };
            store.SaveNow(new SaveState { InProgress = true, Version = "0.0.1", HandNumber = 1 });
            Assert.Null(store.Load());
            Assert.True(store.LastVersionMismatch);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EmptyEngineSave_IsNotTreatedAsSave()
    {
        string dir = TempDir();
        try
        {
            using var store = new SaveStore(dir) { Enabled = true };
            store.SaveNow(new SaveState { InProgress = true, Version = SemanticVersion(), HandNumber = 0 });
            Assert.Null(store.Load());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string SemanticVersion() => BuildInfo.Version.Split(' ')[0];

    private static string TempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "tiisu-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
