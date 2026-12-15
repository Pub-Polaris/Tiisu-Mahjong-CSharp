using Tiisu.Core;
using Xunit;

namespace Tiisu.Core.Tests;

/// <summary>共享 WinChecker 的并发安全（审计 P2-2 的临时保护：整段判定串行）。</summary>
public sealed class WinCheckerConcurrencyTests
{
    private static WinChecker NewChecker() => new(YakuData.LoadDefault());

    [Fact]
    public async Task 多线程共用同一实例_结果与单线程一致()
    {
        var checker = NewChecker();
        string[] specs =
        {
            "m1 m2 m3 m4 m5 m6 m7 m8 m9 p1 p1 p1 s5 s5",
            "m2 m3 m4 p2 p3 p4 s5 s6 s7 z5 z5 z5 m8 m8",
            "m1 m1 m1 m2 m2 m2 m3 m3 m3 m4 m4 m4 m5 m5",
            "p1 p2 p3 p4 p5 p6 s1 s2 s3 s7 s8 s9 z1 z1",
        };
        var hands = specs.Select(s => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Tile.Parse).ToArray()).ToArray();
        var expected = hands.Select(h => checker.CheckWin(h)).ToArray();

        var results = new System.Collections.Concurrent.ConcurrentBag<(int Index, WinResult Result)>();
        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                int index = (worker + i) % hands.Length;
                results.Add((index, checker.CheckWin(hands[index])));
            }
        }));
        await Task.WhenAll(tasks);

        Assert.All(results, item =>
        {
            var want = expected[item.Index];
            Assert.Equal(want.Success, item.Result.Success);
            Assert.Equal(want.TotalFu, item.Result.TotalFu);
            Assert.Equal(want.ActiveYaku.Count, item.Result.ActiveYaku.Count);
        });
    }
}
