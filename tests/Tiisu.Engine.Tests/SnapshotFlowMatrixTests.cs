using Tiisu.Core;
using Tiisu.Engine;
using Tiisu.Engine.Random;
using Xunit;

namespace Tiisu.Engine.Tests;

/// <summary>
/// SNAPSHOT-LTS-4：流局类型矩阵。每格核对账本与分数变化、上一局罚项是否清除、
/// 以及连庄/过庄和本场变化，防止结算页再读到不存在的罚项。
/// </summary>
public sealed class SnapshotFlowMatrixTests
{
    private const int Start = 49000;

    private static List<Tile> Tiles(string spec) =>
        spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Tile.Parse).ToList();

    /// <summary>三组顺子 + 四张单牌，不和也不听。</summary>
    private static List<Tile> Filler() => Tiles("m2 m3 m4 p5 p6 p7 s1 s2 s3 z2 z3 z4 z6");

    private static List<IReadOnlyList<Tile>> Hands(
        List<Tile> seat0, List<Tile> seat1, List<Tile> seat2, List<Tile> seat3) =>
        new() { seat0, seat1, seat2, seat3 };

    private static MahjongEngine Engine(int dealer, int honba, List<IReadOnlyList<Tile>> hands)
    {
        var yaku = YakuData.LoadDefault();
        var engine = new MahjongEngine(
            checker: new WinChecker(yaku),
            yakuData: yaku,
            randomSource: new Mulberry32Random(1),
            ruleset: Ruleset.Qizi);
        engine.SetMode(4);
        engine.HandNumber++;
        engine.StartNewRound(new RoundDeal(dealer, 8, hands));
        engine.RestoreProgress(0, engine.HandNumber, dealer, honba, 0, 0,
            new[] { Start, Start, Start, Start });
        return engine;
    }

    private static void AddAnkan(MahjongEngine engine, int seat)
    {
        engine.Players[seat].AddMeld(MeldType.Ankan, Tiles("z7 z7 z7 z7"));
    }

    private static void AssertLedgerBalances(MahjongEngine engine, int[] before)
    {
        Assert.Empty(engine.LastFlowPenaltyAudit);
        var expected = new int[4];
        foreach (var transfer in engine.LastFlowTransfers)
        {
            expected[transfer.From] -= transfer.Amount;
            expected[transfer.To] += transfer.Amount;
        }

        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(expected[i], engine.Scores[i] - before[i]);
        }
    }

    private static void AssertResultsCleared(MahjongEngine engine)
    {
        Assert.Empty(engine.LastFlowPenalties);
        Assert.Empty(engine.LastFlowTransfers);
        Assert.Empty(engine.LastFlowPenaltyAudit);
    }

    private static void PopulatePreviousFlowPenalty(MahjongEngine engine)
    {
        AddAnkan(engine, 2);
        engine.Flow();
        Assert.NotEmpty(engine.LastFlowPenalties);
        Assert.NotEmpty(engine.LastFlowTransfers);
    }

    private static RonWinner Winner(int seat) =>
        new(seat, new WinSettlement { TotalFu = 2, HandType = HandKind.StandardHand });

    [Fact]
    public void 荒牌流局_无杠无罚项_账本为空且过庄清零本场()
    {
        var engine = Engine(0, 2, Hands(Filler(), Filler(), Filler(), Filler()));
        var before = engine.Scores.ToArray();

        engine.Flow();

        AssertResultsCleared(engine);
        AssertLedgerBalances(engine, before);
        Assert.All(engine.Scores, score => Assert.Equal(Start, score));
        Assert.Equal(1, engine.DealerIndex);
        Assert.Equal(0, engine.Honba);
    }

    [Fact]
    public void 荒牌流局_庄家听牌_连庄且本场加一()
    {
        // 碰白板是 1 赋役牌，保证庄家是「有役听牌」而不是被无役罚的副露听牌。
        var dealerHand = Tiles("m2 m3 m4 p5 p6 p7 s1 s2 s3 z2");
        var engine = Engine(0, 1, Hands(dealerHand, Filler(), Filler(), Filler()));
        engine.Players[0].AddMeld(MeldType.Pon, Tiles("z5 z5 z5"));
        var before = engine.Scores.ToArray();

        engine.Flow();

        Assert.True(engine.FlowTenpai[0]);
        AssertResultsCleared(engine);
        AssertLedgerBalances(engine, before);
        Assert.Equal(0, engine.DealerIndex);
        Assert.Equal(2, engine.Honba);
    }

    [Fact]
    public void 荒牌流局_同时有未听返杠与鸣牌后无役_两套罚项都入账并配平()
    {
        var called = Tiles("m2 m3 m4 p5 p6 p7 s1 s2 s3 z2");
        var engine = Engine(0, 0, Hands(Filler(), called, Filler(), Filler()));
        engine.Players[1].AddMeld(MeldType.Pon, Tiles("m5 m5 m5"));
        AddAnkan(engine, 2);
        var before = engine.Scores.ToArray();

        engine.Flow();

        Assert.Contains(engine.LastFlowTransfers, t => t.Reason == "未听返杠");
        Assert.Contains(engine.LastFlowTransfers, t => t.Reason.StartsWith("鸣牌后无役听牌"));
        AssertLedgerBalances(engine, before);
        Assert.NotEmpty(engine.LastFlowPenalties);
    }

    [Theory]
    [InlineData("九种九牌")]
    [InlineData("十三不靠")]
    public void 推牌流局_不新增罚项且清空上一局荒牌罚项(string reason)
    {
        var engine = Engine(0, 0, Hands(Filler(), Filler(), Filler(), Filler()));
        PopulatePreviousFlowPenalty(engine);
        var afterFlow = engine.Scores.ToArray();

        engine.DeclarePushFlow(reason, 0);

        AssertResultsCleared(engine);
        Assert.Equal(afterFlow, engine.Scores);
        Assert.Equal(2000, engine.PendingNextRoundDelay);
    }

    [Fact]
    public void 四风连打_清空上一局荒牌罚项且不改连庄与本场()
    {
        var wind = "m2 m3 m4 p5 p6 p7 s1 s2 s3 z2 z3 z4 z1";
        var engine = Engine(0, 2, Hands(Tiles(wind), Tiles(wind), Tiles(wind), Tiles(wind)));
        PopulatePreviousFlowPenalty(engine);
        var scoresAfterFlow = engine.Scores.ToArray();
        int dealerAfterFlow = engine.DealerIndex;
        int honbaAfterFlow = engine.Honba;

        foreach (var player in engine.Players)
        {
            Assert.NotNull(engine.Discard(player, Tile.Parse("z1")));
        }

        Assert.True(engine.CheckSpecialFlow());
        AssertResultsCleared(engine);
        Assert.Equal(scoresAfterFlow, engine.Scores);
        Assert.Equal(dealerAfterFlow, engine.DealerIndex);
        Assert.Equal(honbaAfterFlow, engine.Honba);
        Assert.True(engine.RevealHands);
        Assert.Equal(2000, engine.PendingNextRoundDelay);
    }

    [Fact]
    public void 三家和不含庄家_按特殊流局处理并清空上一局荒牌罚项()
    {
        var engine = Engine(0, 1, Hands(Filler(), Filler(), Filler(), Filler()));
        PopulatePreviousFlowPenalty(engine);
        var scoresAfterFlow = engine.Scores.ToArray();
        int dealerAfterFlow = engine.DealerIndex;
        int honbaAfterFlow = engine.Honba;
        int[] winners = Enumerable.Range(0, 4).Where(i => i != dealerAfterFlow).ToArray();

        engine.DeclareMultiRon(winners.Select(Winner).ToArray(), discarderIndex: dealerAfterFlow);

        AssertResultsCleared(engine);
        Assert.Empty(engine.LastRonMulti);
        Assert.Equal(scoresAfterFlow, engine.Scores);
        Assert.Equal(dealerAfterFlow, engine.DealerIndex);
        Assert.Equal(honbaAfterFlow, engine.Honba);
        Assert.Equal(2000, engine.PendingNextRoundDelay);
    }
}
