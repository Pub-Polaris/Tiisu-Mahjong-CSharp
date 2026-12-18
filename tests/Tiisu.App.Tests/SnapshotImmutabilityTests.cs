using Tiisu.App.Runtime;
using Tiisu.Core;
using Tiisu.Engine.Random;
using Xunit;

namespace Tiisu.App.Tests;

/// <summary>SNAPSHOT-LTS-5：TableViewModel 一旦产出，不再随引擎/运行时后续变化而改变。</summary>
public sealed class SnapshotImmutabilityTests
{
    private static MatchRuntime NewRuntime(uint seed) =>
        new(new Settings { RecordTiles = false }, new Mulberry32Random(seed), _ => { },
            saveStore: null, stats: null, roundLog: null, matchSeed: seed)
        {
            AutoPilot = false,
        };

    [Fact]
    public void 继续出牌后旧快照保持原值_新快照使用新集合()
    {
        var runtime = NewRuntime(44);
        runtime.StartMatch(4);
        var old = runtime.Snapshot;
        var oldHand = old.Seats[0].Hand.Select(t => t.Id).ToArray();
        var oldDiscards = old.Seats[0].Discards.Select(t => t.Id).ToArray();
        int oldWall = old.WallCount;
        long oldRevision = old.Revision;

        runtime.Execute(new GameCommand(GameCommandKind.Discard, Index: 0, SnapshotRevision: oldRevision));

        var current = runtime.Snapshot;
        Assert.NotSame(old, current);
        Assert.Equal(oldHand, old.Seats[0].Hand.Select(t => t.Id).ToArray());
        Assert.Equal(oldDiscards, old.Seats[0].Discards.Select(t => t.Id).ToArray());
        Assert.Equal(oldWall, old.WallCount);
        Assert.Equal(oldRevision, old.Revision);

        // 新快照换了新集合，旧快照不持有引擎正在修改的数组/列表。
        Assert.NotSame(old.Seats[0].Hand, current.Seats[0].Hand);
        Assert.NotSame(old.Seats[0].Discards, current.Seats[0].Discards);
        Assert.True(current.Revision > old.Revision);
    }

    [Fact]
    public void 模块侧面修改引擎集合_不影响已产出的快照()
    {
        var runtime = NewRuntime(44);
        runtime.StartMatch(4);
        var snapshot = runtime.Snapshot;
        int human = runtime.HumanIndex;
        var hand = snapshot.Seats[human].Hand.Select(t => t.Id).ToArray();
        var discards = snapshot.Seats[human].Discards.Select(t => t.Id).ToArray();

        runtime.Engine.Players[human].Hand.Clear();
        runtime.Engine.Players[human].Discards.Add(Tile.Parse("m1"));

        Assert.Equal(hand, snapshot.Seats[human].Hand.Select(t => t.Id).ToArray());
        Assert.Equal(discards, snapshot.Seats[human].Discards.Select(t => t.Id).ToArray());
    }
}
