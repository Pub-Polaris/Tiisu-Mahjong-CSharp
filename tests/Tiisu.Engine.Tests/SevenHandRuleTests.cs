using Tiisu.Core;
using Tiisu.Engine;

namespace Tiisu.Engine.Tests;

/// <summary>规则书 4.3：七日终战（七本场流局）直接进入 ALL LAST。</summary>
public sealed class SevenHandRuleTests
{
    private static List<Tile> Filler() => Tiles("m2 m3 m4 p5 p6 p7 s1 s2 s3 z2 z3 z4 z6");

    private static List<Tile> Tiles(string spec) =>
        spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Tile.Parse).ToList();

    private static MahjongEngine NewEngine(int honba, int dealer, int[] scores)
    {
        var hands = new List<IReadOnlyList<Tile>>
        {
            Filler(), Filler(), Filler(), Filler(),
        };

        var engine = new MahjongEngine();
        engine.SetMode(8);
        engine.HandNumber++;
        engine.StartNewRound(new RoundDeal(dealer, 8, hands));
        engine.RestoreProgress(0, 1, dealer, honba, 0, 0, scores);
        return engine;
    }

    [Fact]
    public void 七本场流局_直接跳到ALL_LAST()
    {
        var engine = NewEngine(7, 0, new[] { 70000, 45000, 41000, 40000 });

        engine.Flow();

        Assert.True(engine.WeekEndHandled);
        Assert.Equal(engine.FinalWindIdx, engine.RoundWindIdx);
        Assert.Equal(3, engine.DealerIndex);
        Assert.Equal(0, engine.Honba);
        Assert.Equal(67900, engine.Scores[0]);
        Assert.Equal(42100, engine.Scores[3]);
        Assert.Empty(engine.LastFlowPenaltyAudit);
        Assert.True(engine.AdvanceRound());
    }

    [Fact]
    public void 六本场流局_照常过庄而不跳()
    {
        var engine = NewEngine(6, 0, new[] { 49000, 49000, 49000, 49000 });

        engine.Flow();

        Assert.False(engine.WeekEndHandled);
        Assert.Equal(0, engine.RoundWindIdx);
        Assert.Equal(1, engine.DealerIndex);
        Assert.True(engine.AdvanceRound());
    }
}
