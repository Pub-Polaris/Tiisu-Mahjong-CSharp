using System.Collections.Generic;
using System.Linq;
using Tiisu.App.Runtime;
using Tiisu.App.Ui;
using Tiisu.Core;
using Tiisu.Engine;
using Tiisu.Engine.Random;
using Tiisu.Localization;
using Xunit;

namespace Tiisu.App.Tests;

public sealed class TenpaiHintCacheTests
{
    [Fact]
    public void SameState_ReusesCachedList()
    {
        var runtime = new MatchRuntime(new Settings { RecordTiles = false }, new Mulberry32Random(7), _ => { },
            null, null, null, 7) { AutoPilot = true };
        runtime.StartMatch(4);
        var engine = runtime.Engine;
        var player = engine.Players[runtime.HumanIndex];
        var settings = new Settings { Ruleset = Ruleset.Qizi };
        var cache = new TenpaiHintCache();

        var first = cache.Get(engine, player, settings);
        var second = cache.Get(engine, player, settings);

        Assert.Same(first, second);
    }

    [Fact]
    public void LanguageChange_InvalidatesCachedSummary()
    {
        string previous = L.Language;
        try
        {
            UiText.SetLanguage("zh-CN");
            var engine = NewTenpaiEngine();
            var player = engine.Players[0];
            var cache = new TenpaiHintCache();

            var zh = cache.Get(engine, player, new Settings { Language = "zh-CN", Ruleset = Ruleset.Qizi });
            Assert.False(string.IsNullOrEmpty(zh.Summary));

            UiText.SetLanguage("en-US");
            var en = cache.Get(engine, player, new Settings { Language = "en-US", Ruleset = Ruleset.Qizi });
            Assert.NotSame(zh, en);
            Assert.NotEqual(zh.Summary, en.Summary);
            Assert.Same(en, cache.Get(engine, player, new Settings { Language = "en-US", Ruleset = Ruleset.Qizi }));
        }
        finally
        {
            UiText.SetLanguage(previous);
        }
    }

    [Fact]
    public void NewRound_WithSameHandShape_InvalidatesByEpoch()
    {
        var engine = NewTenpaiEngine();
        var player = engine.Players[0];
        var settings = new Settings { Ruleset = Ruleset.Qizi };
        var cache = new TenpaiHintCache();
        var first = cache.Get(engine, player, settings);
        long firstEpoch = engine.RoundEpoch;

        engine.StartNewRound(new RoundDeal(0, 8, TenpaiHands()));
        var second = cache.Get(engine, engine.Players[0], settings);

        Assert.True(engine.RoundEpoch > firstEpoch);
        Assert.NotSame(first, second);
    }

    [Fact]
    public void SeatSlots_DoNotEvictEachOther()
    {
        var engine = NewTenpaiEngine();
        var cache = new TenpaiHintCache();
        var settings = new Settings { Ruleset = Ruleset.Qizi };

        var seat0 = cache.Get(engine, engine.Players[0], settings);
        cache.Get(engine, engine.Players[1], settings);
        var seat0Again = cache.Get(engine, engine.Players[0], settings);

        Assert.Same(seat0, seat0Again);
    }

    private static List<IReadOnlyList<Tile>> TenpaiHands() => new()
    {
        Tiles("m1 m2 m3 p4 p5 p6 s7 s8 s9 s2 s3 s4 z1"),
        Filler(),
        Filler(),
        Filler(),
    };

    private static List<Tile> Filler() => Tiles("m2 m3 m4 p5 p6 p7 s1 s2 s3 z2 z3 z4 z6");

    private static List<Tile> Tiles(string spec) =>
        spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Tile.Parse).ToList();

    private static MahjongEngine NewTenpaiEngine()
    {
        var engine = new MahjongEngine();
        engine.SetMode(4);
        engine.HandNumber++;
        engine.StartNewRound(new RoundDeal(0, 8, TenpaiHands()));
        return engine;
    }

}
