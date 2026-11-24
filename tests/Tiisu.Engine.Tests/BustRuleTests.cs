using Tiisu.Engine;
using Xunit;

namespace Tiisu.Engine.Tests;

/// <summary>出岭口径（261125 北极星确认）：负分本身不结束，跌到 −7000 或更低才出局。</summary>
public sealed class BustRuleTests
{
    private static MahjongEngine WithScores(params int[] scores)
    {
        var engine = new MahjongEngine();
        engine.RestoreProgress(0, 1, 0, 0, 0, 0, scores);
        return engine;
    }

    [Fact]
    public void NegativeButAboveMinus7000_DoesNotEndMatch()
    {
        var engine = WithScores(-1, 49000, 49000, 49000);
        Assert.False(engine.CheckDeungnyeong());
        Assert.False(engine.GameOver);
        Assert.Equal(-1, engine.Scores[0]);
    }

    [Fact]
    public void Minus7000_EndsMatchAndClamps()
    {
        var engine = WithScores(-7000, 49000, 49000, 49000);
        Assert.True(engine.CheckDeungnyeong());
        Assert.True(engine.GameOver);
        Assert.True(engine.MatchOver);
        Assert.Equal(-7000, engine.Scores[0]);
    }
}
