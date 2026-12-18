using Tiisu.App.Runtime;
using Tiisu.Engine.Random;
using Xunit;

namespace Tiisu.App.Tests;

/// <summary>快照生命周期：上一局的结算投影、待决窗口与本局压力不能带进新一场。</summary>
public sealed class RoundStateResetTests
{
    private static MatchRuntime NewRuntime(uint seed) =>
        new(new Settings { RecordTiles = false }, new Mulberry32Random(seed), _ => { },
            saveStore: null, stats: null, roundLog: null, matchSeed: seed);

    [Fact]
    public void ResetAll_清空上一局结算投影和公开压力()
    {
        var runtime = NewRuntime(7);
        runtime.AllSeatsAi = true;
        runtime.StartMatch(1);

        Assert.NotNull(runtime.LastWinKind);
        Assert.NotEmpty(runtime.RoundStats);

        runtime.ResetAll();

        Assert.Equal(MatchPhase.Idle, runtime.Phase);
        Assert.Null(runtime.LastWinKind);
        Assert.Empty(runtime.LastSettlementDetails);
        Assert.Empty(runtime.RoundStats);
        Assert.Equal(runtime.Engine.Scores, runtime.ScoresAtRoundStart);
        Assert.NotEqual(MatchPhase.RoundEnded, runtime.Phase);
        Assert.All(runtime.Snapshot.Seats, seat =>
        {
            Assert.Equal(0.0, seat.Pressure);
            Assert.Equal(0, seat.ThinkMs);
            Assert.Equal(string.Empty, seat.PaceBand);
        });
    }

    [Fact]
    public void StartMatch_清空上一场结果后才开始新场()
    {
        var runtime = NewRuntime(7);
        runtime.AllSeatsAi = true;
        runtime.StartMatch(1);

        Assert.NotNull(runtime.LastWinKind);

        // 新场保留人类座位；StartMatch 应立即停在人类回合，而不是继续沿用上一场结算投影。
        runtime.AllSeatsAi = false;
        runtime.AutoPilot = false;
        runtime.StartMatch(4);

        // 人类可能在开局第一轮就被 AI 的弃牌提供副露/荣和窗口；只要停在人类决策且没有旧结算即可。
        Assert.Contains(runtime.Phase, new[] { MatchPhase.HumanDiscard, MatchPhase.HumanMeld, MatchPhase.HumanRon });
        Assert.Null(runtime.LastWinKind);
        Assert.Empty(runtime.LastSettlementDetails);
        Assert.Empty(runtime.RoundStats);
        Assert.Equal(runtime.Engine.Scores, runtime.ScoresAtRoundStart);
        Assert.StartsWith("human_", runtime.Snapshot.Phase);
    }
}
