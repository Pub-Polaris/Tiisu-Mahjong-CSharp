using Tiisu.Core;
using Tiisu.Engine;
using Tiisu.Engine.Random;
using Xunit;

namespace Tiisu.Engine.Tests;

/// <summary>三家荣和：不含庄家流局；含庄家且庄家更小 → 子跳庄，庄家向每个子家收 3500。</summary>
public sealed class MultiRonSettlementTests
{
    private static MahjongEngine Engine(int dealer, params int[] scores)
    {
        var yaku = YakuData.LoadDefault();
        var engine = new MahjongEngine(
            checker: new WinChecker(yaku),
            yakuData: yaku,
            randomSource: new Mulberry32Random(1),
            ruleset: Ruleset.Qizi);
        engine.RestoreProgress(0, 1, dealer, 0, 0, 0, scores);
        engine.UpdateSeatWinds();
        foreach (var player in engine.Players)
        {
            player.IsDealer = player.Index == dealer;
        }

        return engine;
    }

    private static WinSettlement Settlement(int fu)
    {
        var settlement = new WinSettlement { TotalFu = fu, HandType = HandKind.StandardHand };
        settlement.ActiveYaku.Add(new WinYaku { Name = "断幺九", Fu = 2 });
        return settlement;
    }

    [Fact]
    public void DoubleRon_ChildLarger_SettlesBoth()
    {
        var engine = Engine(0, 49000, 49000, 49000, 49000);
        engine.DeclareMultiRon(new[]
        {
            new RonWinner(0, Settlement(2)),
            new RonWinner(1, Settlement(7)),
        }, discarderIndex: 2);

        Assert.Equal(2, engine.LastRonMulti.Count);
        Assert.Contains(engine.LastRonMulti, w => w.PlayerIndex == 0);
        Assert.Contains(engine.LastRonMulti, w => w.PlayerIndex == 1);
        Assert.Equal(51100, engine.Scores[0]);
        Assert.Equal(56000, engine.Scores[1]);
        Assert.Equal(39900, engine.Scores[2]);
    }

    [Fact]
    public void DoubleRon_ChildEqualDealer_NoChildJump()
    {
        var engine = Engine(0, 49000, 49000, 49000, 49000);
        engine.DeclareMultiRon(new[]
        {
            new RonWinner(0, Settlement(7)),
            new RonWinner(1, Settlement(7)),
        }, discarderIndex: 2);

        Assert.Equal(2, engine.LastRonMulti.Count);
        Assert.Equal(0, engine.DealerIndex);
    }

    [Fact]
    public void FourPairsSeven_DoesNotAddMaInMultiRon()
    {
        var engine = Engine(0, 49000, 49000, 49000, 49000);
        var settlement = new WinSettlement
        {
            TotalFu = 7,
            HandType = HandKind.SevenPairs,
            ResolvedMaFu = 2,
        };
        settlement.ActiveYaku.Add(new WinYaku { Name = "四子七对", Fu = 7, FixedPoints = 7000 });

        engine.DeclareMultiRon(new[] { new RonWinner(1, settlement) }, discarderIndex: 2);

        Assert.Equal(7, engine.LastRonMulti[0].TotalFu);
        Assert.DoesNotContain(settlement.ActiveYaku, y => y.Name == "赐马");
    }

    [Fact]
    public void TripleRobKan_DealerSmaller_UsesChildJump()
    {
        var engine = Engine(0, 49000, 49000, 49000, 49000);
        engine.DeclareMultiRon(new[]
        {
            new RonWinner(0, Settlement(2)),
            new RonWinner(1, Settlement(7)),
            new RonWinner(2, Settlement(7)),
        }, discarderIndex: 3);

        Assert.Equal(2, engine.LastRonMulti.Count);
        Assert.DoesNotContain(engine.LastRonMulti, w => w.PlayerIndex == 0);
        Assert.Equal(56000, engine.Scores[0]);
    }

    [Fact]
    public void TripleRon_WithoutDealer_IsSpecialFlow()
    {
        var engine = Engine(0, 49000, 49000, 49000, 49000);
        engine.DeclareMultiRon(new[]
        {
            new RonWinner(1, Settlement(7)),
            new RonWinner(2, Settlement(7)),
            new RonWinner(3, Settlement(7)),
        }, discarderIndex: 0);

        Assert.True(engine.GameOver);
        Assert.Empty(engine.LastRonMulti);
        Assert.All(engine.Scores, score => Assert.Equal(49000, score));
    }

    [Fact]
    public void TripleRon_DealerSmaller_DealerCollects3500FromEachChild()
    {
        var engine = Engine(0, 49000, 49000, 49000, 49000);
        engine.DeclareMultiRon(new[]
        {
            new RonWinner(0, Settlement(2)),
            new RonWinner(1, Settlement(7)),
            new RonWinner(2, Settlement(7)),
        }, discarderIndex: 3);

        // 庄家的和牌不成立：+3500×2；两个子家各付 3500 后，从放铳者 3 收 7000。
        Assert.Equal(56000, engine.Scores[0]);
        Assert.Equal(52500, engine.Scores[1]);
        Assert.Equal(52500, engine.Scores[2]);
        Assert.Equal(35000, engine.Scores[3]);
        Assert.Equal(2, engine.LastRonMulti.Count);
        Assert.DoesNotContain(engine.LastRonMulti, w => w.PlayerIndex == 0);
    }

    [Fact]
    public void TripleRon_DealerNotSmaller_SettlesAllWinners()
    {
        var engine = Engine(0, 49000, 49000, 49000, 49000);
        engine.DeclareMultiRon(new[]
        {
            new RonWinner(0, Settlement(9)),
            new RonWinner(1, Settlement(7)),
            new RonWinner(2, Settlement(7)),
        }, discarderIndex: 3);

        Assert.Equal(3, engine.LastRonMulti.Count);
        Assert.Equal(1, engine.Honba);
        Assert.Equal(0, engine.DealerIndex);
    }
}
