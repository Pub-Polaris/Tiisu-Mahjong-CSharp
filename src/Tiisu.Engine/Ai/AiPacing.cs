using System;

namespace Tiisu.Engine.Ai;

/// <summary>公开反应节奏：逻辑时间 deterministic，真实等待由调用方决定。</summary>
public static class AiPacing
{
    public const int MinReactionMs = 120;
    public const int MaxReactionMs = 1800;

    public static int ComputeReactionMs(
        AiPersona persona,
        double pressure,
        int wallCount,
        int shanten,
        uint seed,
        int seat,
        int round,
        double scale = 1.0)
    {
        AiPersona p = (persona ?? AiPersonaCatalog.Default).Clamped();
        double tempo = p.Tempo;
        double volatility = p.Volatility;
        double pressureTerm = Math.Clamp(pressure, 0.0, 1.0) * p.PressureGain;

        // 中盘/听牌更慢一点，但不是真实长考；只是节奏信号。
        double stateTerm = shanten <= 0 ? 220 : shanten <= 2 ? 90 : 0;
        double wallTerm = wallCount <= 20 ? 120 : 0;
        double baseMs = p.BaseReactionMs
                        * (1.0 + 0.18 * (AiPersona.Neutral - tempo))
                        + stateTerm + wallTerm
                        + pressureTerm * 260;

        double jitter = Jitter(seed, seat, round) * p.ReactionJitterMs
                        * (0.5 + 0.5 * volatility);
        double value = (baseMs + jitter) * (double.IsFinite(scale) ? scale : 1.0);
        return Math.Clamp((int)Math.Round(value), MinReactionMs, MaxReactionMs);
    }

    public static string Band(int reactionMs) =>
        reactionMs <= 500 ? "fast" : reactionMs <= 1000 ? "normal" : "slow";

    private static double Jitter(uint seed, int seat, int round)
    {
        unchecked
        {
            uint h = seed * 1664525u + 1013904223u;
            h ^= (uint)(seat + 1) * 2654435761u;
            h ^= (uint)(round + 1) * 2246822519u;
            h ^= h >> 13;
            h *= 3266489917u;
            h ^= h >> 16;
            return (h & 0xFFFF) / 65535.0;
        }
    }
}

/// <summary>
/// 桌上压力：只由公开动作/反应节奏驱动，不读隐藏手牌或牌山。
/// 值 0..1；每座位独立。
/// </summary>
public sealed class TablePressure
{
    private readonly double[] _values = new double[4];

    public double this[int seat] => seat is >= 0 and < 4 ? _values[seat] : 0.0;

    /// <summary>四家压力只读快照（供 UI 诊断）。</summary>
    public IReadOnlyList<double> Values => _values;

    public void Reset() => Array.Clear(_values);

    public void Decay(int seat)
    {
        if (seat is >= 0 and < 4)
        {
            _values[seat] = Math.Clamp(_values[seat] * 0.82, 0.0, 1.0);
        }
    }

    public void ObserveReaction(int actor, int reactionMs, double aggression)
    {
        if (actor is < 0 or > 3)
        {
            return;
        }

        // 对旁观者：快节奏/高攻击性对手会加压；慢节奏会减压。
        double speed = reactionMs <= 500 ? 0.12 : reactionMs >= 1100 ? -0.06 : 0.0;
        double gain = Math.Clamp(aggression, 0.0, 2.0) * 0.5;
        Add(actor, speed * gain);
        for (int seat = 0; seat < 4; seat++)
        {
            if (seat != actor)
            {
                Add(seat, speed * gain * 0.7);
            }
        }
    }

    public void ObserveCall(int actor)
    {
        Add(actor, 0.10);
        for (int seat = 0; seat < 4; seat++)
        {
            if (seat != actor)
            {
                Add(seat, 0.04);
            }
        }
    }

    public void ObserveWin(int winner)
    {
        for (int seat = 0; seat < 4; seat++)
        {
            Add(seat, seat == winner ? -0.18 : 0.14);
        }
    }

    private void Add(int seat, double delta)
    {
        if (seat is >= 0 and < 4)
        {
            _values[seat] = Math.Clamp(_values[seat] + delta, 0.0, 1.0);
        }
    }
}
