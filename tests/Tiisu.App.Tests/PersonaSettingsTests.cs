using System.Linq;
using Tiisu.App.Runtime;
using Tiisu.Engine.Ai;
using Tiisu.Engine.Random;
using Xunit;

namespace Tiisu.App.Tests;

public sealed class PersonaSettingsTests
{
    [Fact]
    public void MatchRuntime_RotatesPersonaNamesAcrossMatches()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { 4, 4, 4, 4 },
            AiPersonaMode = true,
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(11), _ => { }, matchSeed: 11)
        {
            AllSeatsAi = true,
            AiStepDelayMilliseconds = 0,
        };

        var names = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < 6; i++)
        {
            runtime.StartMatch(1);
            foreach (var player in runtime.Engine.Players)
            {
                names.Add(player.Name);
            }
        }

        Assert.True(names.Count >= 3, "6 场应出现至少 3 个不同角色名");
    }

    [Fact]
    public void MatchRuntime_FixedPersonaSeedKeepsSameRoster()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { 4, 4, 4, 4 },
            AiPersonaMode = true,
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(11), _ => { }, matchSeed: 11)
        {
            AllSeatsAi = true,
            AiStepDelayMilliseconds = 0,
            RotatePersonaPerMatch = false,
        };

        runtime.StartMatch(1);
        var first = runtime.Engine.Players.Select(p => p.Name).ToArray();
        runtime.StartMatch(1);
        var second = runtime.Engine.Players.Select(p => p.Name).ToArray();
        Assert.Equal(first, second);
    }

    [Fact]
    public void MatchRuntime_HumanTableStillRotatesAiPersonas()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { -1, 4, 4, 4 },
            AiPersonaMode = true,
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(13), _ => { }, matchSeed: 13)
        {
            AiStepDelayMilliseconds = 0,
        };

        var names = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < 8; i++)
        {
            runtime.StartMatch(1);
            foreach (var player in runtime.Engine.Players.Skip(1))
            {
                names.Add(player.Name);
            }
        }

        Assert.True(names.Count >= 3, "人类牌桌连续 8 场应至少出现 3 个不同 AI 角色名");
    }

    [Fact]
    public void MatchRuntime_ManualSeatPersonasOverrideRotation()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { -1, 4, 4, 4 },
            AiPersonaMode = true,
            AiSeatPersonas = new[] { "", "yan", "sun", "xian" },
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(17), _ => { }, matchSeed: 17)
        {
            AllSeatsAi = true,
            AiStepDelayMilliseconds = 0,
        };

        runtime.StartMatch(1);
        Assert.Equal("砚", runtime.Engine.Players[1].Name);
        Assert.Equal("隼", runtime.Engine.Players[2].Name);
        Assert.Equal("弦", runtime.Engine.Players[3].Name);
    }

    [Fact]
    public void MatchRuntime_ApplySettingsUpdatesPersonaRotation()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { 4, 4, 4, 4 },
            AiPersonaMode = true,
            AiPersonaRotate = true,
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(19), _ => { }, matchSeed: 19)
        {
            AllSeatsAi = true,
            AiStepDelayMilliseconds = 0,
        };

        runtime.ApplySettings(new Settings
        {
            AiSeatLocks = new[] { 4, 4, 4, 4 },
            AiPersonaMode = true,
            AiPersonaRotate = false,
            RecordTiles = false,
        });
        runtime.StartMatch(1);
        var first = runtime.Engine.Players.Select(p => p.Name).ToArray();
        runtime.StartMatch(1);
        var second = runtime.Engine.Players.Select(p => p.Name).ToArray();
        Assert.Equal(first, second);
    }

    [Fact]
    public void MatchRuntime_DuplicateManualPersonasAreDeduplicated()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { -1, 4, 4, 4 },
            AiPersonaMode = true,
            AiSeatPersonas = new[] { "", "yan", "yan", "xian" },
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(23), _ => { }, matchSeed: 23)
        {
            AllSeatsAi = true,
            AiStepDelayMilliseconds = 0,
        };

        runtime.StartMatch(1);
        var names = runtime.Engine.Players.Skip(1).Select(p => p.Name).ToArray();
        Assert.Equal(names.Length, names.Distinct().Count());
    }

    [Fact]
    public void MatchRuntime_HumanTableShowsAllPersonasWithinEightMatches()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { -1, 4, 4, 4 },
            AiPersonaMode = true,
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(29), _ => { }, matchSeed: 29)
        {
            AiStepDelayMilliseconds = 0,
        };

        var names = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < 8; i++)
        {
            runtime.StartMatch(1);
            foreach (var player in runtime.Engine.Players.Skip(1))
            {
                names.Add(player.Name);
            }
        }

        Assert.Equal(AiPersonaCatalog.All.Count, names.Count);
    }

    [Fact]
    public void MatchRuntime_UsesPersonaNamesAndPublicReaction()
    {
        var settings = new Settings
        {
            AiSeatLocks = new[] { 4, 4, 4, 4 },
            AiPersonaMode = true,
            RecordTiles = false,
        };
        var runtime = new MatchRuntime(settings, new Mulberry32Random(11), _ => { }, matchSeed: 11)
        {
            AllSeatsAi = true,
            AiStepDelayMilliseconds = 0,
        };
        runtime.StartMatch(1);

        Assert.DoesNotContain(runtime.Engine.Players, p => p.Name.StartsWith("AI", System.StringComparison.Ordinal));
        Assert.Contains(runtime.Events, e => e.Type == "reaction");
        Assert.All(runtime.Snapshot.Seats.Skip(1), seat => Assert.False(string.IsNullOrEmpty(seat.Archetype)));
    }
    [Fact]
    public void Settings_CloneCopiesPersonaFields()
    {
        var source = new Settings
        {
            AiPersonaMode = false,
            AiPersonaStyle = true,
            AiPersonaRotate = false,
            AiSeatPersonas = new[] { "", "sun", "xian", "yue" },
            AiReactionScale = 1.25,
        };

        Settings copy = source.Clone();
        Assert.False(copy.AiPersonaMode);
        Assert.True(copy.AiPersonaStyle);
        Assert.False(copy.AiPersonaRotate);
        Assert.Equal(source.AiSeatPersonas, copy.AiSeatPersonas);
        Assert.Equal(1.25, copy.AiReactionScale);
        Assert.Equal("sun", copy.AiSeatPersonas[1]);
    }

    [Fact]
    public void Settings_PersonaStyleIsOptInByDefault()
    {
        var settings = new Settings();
        Assert.True(settings.AiPersonaMode);
        Assert.False(settings.AiPersonaStyle);
    }

    [Fact]
    public void PersonaCatalog_DefaultAndLookup()
    {
        Assert.Equal("yue", AiPersonaCatalog.Default.Id);
        Assert.Equal("sun", AiPersonaCatalog.Get("sun").Id);
        Assert.Equal("yue", AiPersonaCatalog.Get("missing").Id);
        Assert.Equal(AiPersonaCatalog.All.Count, AiPersonaCatalog.Pick(1, 8).Distinct().Count());
    }

    [Fact]
    public void Settings_InvalidPersonaIdFallsBackWhenCloned()
    {
        var source = new Settings
        {
            AiSeatPersonas = new[] { "not-a-persona", "sun", "", "xian" },
        };
        Settings copy = source.Clone();
        Assert.Equal(AiPersonaCatalog.Default.Id, copy.AiSeatPersonas[0]);
        Assert.Equal("sun", copy.AiSeatPersonas[1]);
        Assert.Equal(string.Empty, copy.AiSeatPersonas[2]);
        Assert.Equal("xian", copy.AiSeatPersonas[3]);
    }
}
