using System.Linq;
using Tiisu.App.Runtime;
using Tiisu.Engine.Random;
using Xunit;

namespace Tiisu.App.Tests;

/// <summary>读档恢复走强类型 API（复核 P3-13），不是反射。</summary>
public sealed class MatchResumeTests
{
    [Fact]
    public void Resume_恢复场况与点数()
    {
        var runtime = new MatchRuntime(
            new Settings(),
            new Mulberry32Random(11),
            _ => { },
            saveStore: null,
            stats: null,
            roundLog: null,
            matchSeed: 11);

        var save = new SaveState
        {
            InProgress = true,
            ModeTarget = 4,
            HandsPlayed = 3,
            HandNumber = 2,
            Scores = new[] { 51000, 49000, 47000, 45000 },
            DealerIndex = 2,
            Honba = 2,
            RoundWindIdx = 1,
            DealerCount = 3,
            IsCalled = new[] { false, true, false, false },
            CallWinBanned = new[] { false, false, true, false },
            CallWinBannedNextHand = new[] { false, false, false, true },
        };

        runtime.Resume(save);

        Assert.Equal(3, runtime.Engine.HandsPlayed);
        Assert.Equal(2, runtime.Engine.DealerIndex);
        Assert.Equal(2, runtime.Engine.Honba);
        Assert.Equal(1, runtime.Engine.RoundWindIdx);
        Assert.Equal(3, runtime.Engine.DealerCount);
        Assert.Equal(new[] { 51000, 49000, 47000, 45000 }, runtime.Engine.Scores);

        // RestoreCallState 生效后，StartNewRound 会把「下局禁和」轮转成本局禁和、清掉下局标记。
        // 反过来说：这三条断言能证明存档里的禁和标记确实进了引擎，不是被丢掉的。
        Assert.Equal(new[] { false, false, false, true }, runtime.Engine.CallWinBanned);
        Assert.All(runtime.Engine.CallWinBannedNextHand, banned => Assert.False(banned));
        Assert.All(runtime.Engine.Players, player => Assert.False(player.IsCalled));
    }

    [Fact]
    public void Resume_快照恢复后结算基线使用当前点数()
    {
        var first = new MatchRuntime(
            new Settings(),
            new Mulberry32Random(31),
            _ => { },
            saveStore: null,
            stats: null,
            roundLog: null,
            matchSeed: 31);
        first.StartMatch(16);
        SaveState save = first.CaptureSave(inProgress: true);
        int[] scores = { 60000, 70000, 80000, 98000 };
        save.Scores = scores;
        save.Snapshot!.Scores = scores;

        var second = new MatchRuntime(
            new Settings(),
            new Mulberry32Random(37),
            _ => { },
            saveStore: null,
            stats: null,
            roundLog: null,
            matchSeed: 37);
        second.Resume(save);

        Assert.Equal(scores, second.ScoresAtRoundStart);
    }

    [Fact]
    public void Resume_恢复当前手牌和牌山()
    {
        var first = new MatchRuntime(
            new Settings(),
            new Mulberry32Random(19),
            _ => { },
            saveStore: null,
            stats: null,
            roundLog: null,
            matchSeed: 19);
        first.StartMatch(4);
        SaveState save = first.CaptureSave(inProgress: true);
        int[] hands = save.Snapshot!.Players.Select(p => p.Hand.Count).ToArray();
        int wall = save.Snapshot.Wall.Count;
        int[] discards = save.Snapshot.Players.Select(p => p.Discards.Count).ToArray();

        var second = new MatchRuntime(
            new Settings(),
            new Mulberry32Random(23),
            _ => { },
            saveStore: null,
            stats: null,
            roundLog: null,
            matchSeed: 23);
        second.Resume(save);

        Assert.Equal(hands, second.Engine.Players.Select(p => p.Hand.Count).ToArray());
        Assert.Equal(wall, second.Engine.Wall.Count);
        Assert.Equal(discards, second.Engine.Players.Select(p => p.Discards.Count).ToArray());
        Assert.Equal(first.Engine.HandNumber, second.Engine.HandNumber);
    }
}

