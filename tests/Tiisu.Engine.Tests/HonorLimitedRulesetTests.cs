using System.Collections.Generic;
using System.Linq;
using Tiisu.Core;
using Tiisu.Engine;
using Tiisu.Engine.Deal;
using Tiisu.Engine.Random;
using CoreMeld = Tiisu.Core.Meld;

namespace Tiisu.Engine.Tests;

/// <summary>限定牌组测试模式：100 张、字牌/七对计分、只自摸。</summary>
public sealed class HonorLimitedRulesetTests
{
    private static List<Tile> H(string spec)
    {
        var tiles = new List<Tile>();
        foreach (string part in spec.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
        {
            char suitChar = part[^1];
            Suit suit = suitChar switch
            {
                'm' => Suit.Man,
                'p' => Suit.Pin,
                's' => Suit.Sou,
                'z' => Suit.Honor,
                _ => throw new System.ArgumentException(part),
            };
            foreach (char digit in part[..^1])
            {
                tiles.Add(new Tile(suit, digit - '0'));
            }
        }

        return tiles;
    }

    private static WinResult Check(string spec, string? seatWind = "东", string? roundWind = "南")
    {
        var checker = new WinChecker(YakuData.LoadDefault(), ruleset: Ruleset.HonorLimited);
        return checker.CheckWin(
            H(spec),
            selfDraw: true,
            hasCalled: false,
            ankanCount: 0,
            minkanCount: 0,
            melds: System.Array.Empty<CoreMeld>(),
            firstTurn: false,
            winTile: null,
            context: new WinContext { SeatWind = seatWind, RoundWind = roundWind });
    }

    [Fact]
    public void 限定牌组_一百张且不含四五六()
    {
        var deck = TileSetFactory.CreateDeck(Ruleset.HonorLimited);

        Assert.Equal(100, deck.Count);
        Assert.Equal(28, deck.Count(t => t.IsHonor));
        Assert.DoesNotContain(deck, t => !t.IsHonor && t.Num is 4 or 5 or 6);
        Assert.Equal(4, deck.Count(t => t == new Tile(Suit.Man, 1)));
        Assert.Equal(4, deck.Count(t => t == new Tile(Suit.Honor, 7)));
    }

    [Fact]
    public void 限定牌组_发牌和牌山按一百张切()
    {
        var layout = RoundDealFactory.Cut(0, new Mulberry32Random(123), Ruleset.HonorLimited);

        Assert.Equal(100, layout.ShuffledDeck.Count);
        Assert.Equal(53, layout.Deal.Hands.Sum(h => h.Count));
        Assert.All(layout.Deal.Hands, hand => Assert.DoesNotContain(hand, t => !t.IsHonor && t.Num is 4 or 5 or 6));
        Assert.Equal(96, layout.Wall.Wall.Count);
    }

    [Fact]
    public void 限定牌组_引擎开局后牌山为四十三张()
    {
        var engine = new MahjongEngine(ruleset: Ruleset.HonorLimited);
        engine.SetMode(1);
        var layout = RoundDealFactory.Cut(0, new Mulberry32Random(123), Ruleset.HonorLimited);

        engine.StartNewRound(layout.Deal);

        Assert.Equal(100, engine.DeckSize);
        Assert.Equal(4, engine.Rinshan.Count);
        Assert.Equal(43, engine.Wall.Count);
        Assert.False(engine.AllowsRon);
    }

    [Fact]
    public void 限定牌组_只能自摸_荣和加分不成立()
    {
        var engine = new MahjongEngine(ruleset: Ruleset.HonorLimited);
        engine.SetMode(1);
        var layout = RoundDealFactory.Cut(0, new Mulberry32Random(7), Ruleset.HonorLimited);
        engine.StartNewRound(layout.Deal);
        var before = engine.Scores.ToArray();

        engine.DeclareWin(0, selfDraw: false, new WinSettlement { TotalFu = 10 }, discarderIndex: 1);

        Assert.Equal(before, engine.Scores.ToArray());
        Assert.False(engine.GameOver);
    }

    [Fact]
    public void 限定牌组_和牌只给赢家加分()
    {
        var engine = new MahjongEngine(ruleset: Ruleset.HonorLimited);
        engine.SetMode(1);
        var layout = RoundDealFactory.Cut(0, new Mulberry32Random(9), Ruleset.HonorLimited);
        engine.StartNewRound(layout.Deal);
        var before = engine.Scores.ToArray();

        engine.DeclareWin(0, selfDraw: true, new WinSettlement { TotalFu = 10 });

        Assert.Equal(before[0] + 10, engine.Scores[0]);
        Assert.Equal(before[1], engine.Scores[1]);
        Assert.Equal(before[2], engine.Scores[2]);
        Assert.Equal(before[3], engine.Scores[3]);
        Assert.True(engine.GameOver);
    }

    [Fact]
    public void 七对_叠自风对二和对风对一()
    {
        var result = Check("1122m 7788p 99s 11z 33z", seatWind: "east", roundWind: "south");

        Assert.True(result.Success);
        Assert.Equal(10, result.TotalFu);
        Assert.Contains(result.ActiveYaku, y => y.Name == "七对子" && y.Fu == 7);
        Assert.Contains(result.ActiveYaku, y => y.Name == "自风对" && y.Fu == 2);
        Assert.Contains(result.ActiveYaku, y => y.Name == "对风对" && y.Fu == 1);
    }

    [Fact]
    public void 四子七对_固定八点()
    {
        var result = Check("1111m 22p 33p 77s 88s 11z");

        Assert.True(result.Success);
        Assert.Equal(8, result.TotalFu);
        Assert.Single(result.ActiveYaku);
        Assert.Equal("四子七对", result.ActiveYaku[0].Name);
    }

    [Fact]
    public void 大七星_固定十四点()
    {
        var result = Check("11z 22z 33z 44z 55z 66z 77z");

        Assert.True(result.Success);
        Assert.Equal(14, result.TotalFu);
        Assert.Single(result.ActiveYaku);
        Assert.Equal("大七星", result.ActiveYaku[0].Name);
    }

    [Fact]
    public void 大四喜_固定十六点()
    {
        var result = Check("111z 222z 333z 444z 55m");

        Assert.True(result.Success);
        Assert.Equal(16, result.TotalFu);
        Assert.Single(result.ActiveYaku);
        Assert.Equal("大四喜", result.ActiveYaku[0].Name);
    }

    [Fact]
    public void 小四喜_固定八点()
    {
        var result = Check("111z 222z 333z 44z 123m");

        Assert.True(result.Success);
        Assert.Equal(8, result.TotalFu);
        Assert.Single(result.ActiveYaku);
        Assert.Equal("小四喜", result.ActiveYaku[0].Name);
    }

    [Fact]
    public void 三元_按龙刻合计不加高档()
    {
        var result = Check("555z 666z 777z 123m 11p");

        Assert.True(result.Success);
        Assert.Equal(3, result.TotalFu);
        Assert.Contains(result.ActiveYaku, y => y.Name == "大三元" && y.Fu == 3);
        Assert.DoesNotContain(result.ActiveYaku, y => y.Name == "大三元" && y.Fu == 28);
    }

    [Fact]
    public void 单龙刻_一点()
    {
        var result = Check("555z 123m 789m 123p 11s");

        Assert.Equal(1, result.TotalFu);
        Assert.Contains(result.ActiveYaku, y => y.Name == "龙刻" && y.Fu == 1);
    }

    [Fact]
    public void 标准型_同风刻按四点()
    {
        var result = Check("111z 123m 789m 123p 55s", seatWind: "east", roundWind: "east");

        Assert.Equal(4, result.TotalFu);
        Assert.Contains(result.ActiveYaku, y => y.Name == "自风刻" && y.Fu == 4);
    }

    [Fact]
    public void 标准型_普通顺子刻子形状役不计_仍可零分和()
    {
        var result = Check("123m 789m 123p 789s 11z");

        Assert.True(result.Success);
        Assert.Equal(0, result.TotalFu);
        Assert.Empty(result.ActiveYaku);
    }

    [Fact]
    public void 标准型_雀头对子不计()
    {
        var result = Check("123m 789m 123p 789s 11z", seatWind: "east", roundWind: "south");

        Assert.Equal(0, result.TotalFu);
        Assert.DoesNotContain(result.ActiveYaku, y => y.Name.Contains("雀头"));
    }

    [Fact]
    public void 无起和线_一点也能和()
    {
        var result = Check("555z 123m 789m 123p 11s");

        Assert.True(result.Success);
        Assert.Equal(1, result.TotalFu);
    }
}
