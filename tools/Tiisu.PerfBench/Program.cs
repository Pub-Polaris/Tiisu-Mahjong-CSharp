using System.Diagnostics;
using System.Globalization;
using Tiisu.Core;
using Tiisu.Engine;
using Tiisu.Engine.Ai;
using Tiisu.Engine.Random;
using EngineMeld = Tiisu.Engine.Meld;

namespace Tiisu.PerfBench;

/// <summary>
/// 无依赖的性能基线：测量 AI 热路径的耗时与分配量。
/// 运行：dotnet run -c Release --project tools/Tiisu.PerfBench
/// </summary>
internal static class Program
{
    private static long _sink;

    private static void Main()
    {
        var hand = Tiles("123m456p789s1122z");
        var melds = Array.Empty<EngineMeld>();
        var river = Tiles("1m2m3m4p5p6p7s8s9s1z2z3z4z");
        IReadOnlyList<IReadOnlyList<Tile>> rivers = new IReadOnlyList<Tile>[]
        {
            river,
            Array.Empty<Tile>(),
            Array.Empty<Tile>(),
            Array.Empty<Tile>(),
        };
        IReadOnlyList<EngineMeld> noMelds = Array.Empty<EngineMeld>();
        var ctx = new AiDecisionContext(
            hand,
            noMelds,
            Array.Empty<Tile>(),
            rivers,
            noMelds,
            0,
            70,
            new[] { 25000, 25000, 25000, 25000 },
            SeatWind.East,
            SeatWind.East,
            0,
            0);
        var rng = new Mulberry32Random(123456);

        Measure("Shanten.Calculate", 50_000, () =>
        {
            var r = Shanten.Calculate(hand);
            return r.Shanten + (int)r.Kind;
        });

        Measure("Ukeire.Calculate", 2_000, () =>
        {
            var r = Ukeire.Calculate(hand, noMelds, rivers);
            return r.TotalRemaining + r.Entries.Count;
        });

        Measure("TieredAi.Decide(Hard)", 1_000, () =>
        {
            var r = TieredAi.Decide(ctx, AiLevel.Hard, rng);
            return r.Index;
        });

        var mcts = new MctsOptions(64, 8, TimeSpan.FromMinutes(10));
        Measure("MctsAi.ChooseDiscard(64 sims)", 50, () =>
        {
            var index = MctsAi.ChooseDiscard(ctx, rng, mcts);
            return index;
        });

        if (NeuralPolicyAi.Available)
        {
            Measure("NeuralPolicy.ScoreDiscards", 200, () =>
            {
                var picks = NeuralPolicyAi.ScoreDiscards(ctx);
                return picks.Count;
            });
        }
        else
        {
            Console.WriteLine("NeuralPolicy: weights unavailable, skipped");
        }

        Console.WriteLine($"sink={_sink}");
    }

    private static void Measure(string name, int iterations, Func<int> action)
    {
        // 预热，减少 JIT 首次编译对结果的影响。
        for (int i = 0; i < Math.Min(32, iterations); i++)
        {
            _sink += action();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            _sink += action();
        }

        sw.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
        double msPerOp = sw.Elapsed.TotalMilliseconds / iterations;
        double bytesPerOp = allocated / (double)iterations;
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0,-28} {1,10:F3} ms/op {2,12:F0} B/op",
            name,
            msPerOp,
            bytesPerOp));
    }

    private static List<Tile> Tiles(string spec)
    {
        var result = new List<Tile>();
        var digits = new List<char>();
        foreach (char c in spec)
        {
            if (char.IsDigit(c))
            {
                digits.Add(c);
                continue;
            }

            char suit = char.ToLowerInvariant(c);
            foreach (char digit in digits)
            {
                result.Add(Tile.Parse(suit + digit.ToString(CultureInfo.InvariantCulture)));
            }

            digits.Clear();
        }

        return result;
    }
}
