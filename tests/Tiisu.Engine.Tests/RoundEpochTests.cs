using Tiisu.Core;
using Tiisu.Engine;

namespace Tiisu.Engine.Tests;

public sealed class RoundEpochTests
{
    private static List<Tile> Filler() => "m2 m3 m4 p5 p6 p7 s1 s2 s3 z2 z3 z4 z6"
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Tile.Parse).ToList();

    private static List<IReadOnlyList<Tile>> Hands() => new() { Filler(), Filler(), Filler(), Filler() };

    [Fact]
    public void StartNewRound_Increments_RoundEpoch_AndSnapshotCarriesIt()
    {
        var engine = new MahjongEngine();
        engine.SetMode(4);
        engine.StartNewRound(new RoundDeal(0, 8, Hands()));
        long first = engine.RoundEpoch;
        engine.StartNewRound(new RoundDeal(1, 8, Hands()));

        Assert.True(engine.RoundEpoch > first);
        var snapshot = engine.CaptureSnapshot();
        Assert.Equal(engine.RoundEpoch, snapshot.RoundEpoch);

        var restored = new MahjongEngine();
        restored.RestoreSnapshot(snapshot);
        Assert.Equal(engine.RoundEpoch, restored.RoundEpoch);
    }
}
