using System;
using System.Collections.Generic;
using System.Linq;
using Tiisu.Engine.Random;

namespace Tiisu.Engine.Ai;

/// <summary>
/// 一个角色化 AI 的稳定人格。Traits 全部 0..2，1 = 中性。
/// Tempo/Volatility 是新增维度；Reaction 相关字段用于公开节奏和桌上压力。
/// </summary>
public sealed record AiPersona(
    string Id,
    string NameKey,
    string ArchetypeKey,
    double Attack,
    double Defense,
    double Meld,
    double Value,
    double Pursuit,
    double Tempo,
    double Volatility,
    int BaseReactionMs,
    int ReactionJitterMs,
    double PressureGain)
{
    public const double Min = 0.0;
    public const double Max = 2.0;
    public const double Neutral = 1.0;

    public AiStyle ToStyle() => new()
    {
        Attack = Attack,
        Defense = Defense,
        Meld = Meld,
        Value = Value,
        Pursuit = Pursuit,
    };

    public AiPersona Clamped() => this with
    {
        Attack = Clamp(Attack),
        Defense = Clamp(Defense),
        Meld = Clamp(Meld),
        Value = Clamp(Value),
        Pursuit = Clamp(Pursuit),
        Tempo = Clamp(Tempo),
        Volatility = Clamp(Volatility),
        BaseReactionMs = Math.Clamp(BaseReactionMs, 120, 1600),
        ReactionJitterMs = Math.Clamp(ReactionJitterMs, 0, 800),
        PressureGain = double.IsFinite(PressureGain) ? Math.Clamp(PressureGain, 0.0, 1.5) : 0.6,
    };

    private static double Clamp(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, Min, Max) : Neutral;
}

/// <summary>首版 8 个以内置常量的角色目录；后续可换成 personas.json。</summary>
public static class AiPersonaCatalog
{
    public static IReadOnlyList<AiPersona> All { get; } = new[]
    {
        new AiPersona("yan", "persona.yan.name", "persona.archetype.steady",
            0.8, 1.5, 0.9, 0.9, 0.6, 0.8, 0.5, 850, 260, 0.55),
        new AiPersona("sun", "persona.sun.name", "persona.archetype.aggressive",
            1.6, 0.7, 1.2, 1.1, 1.1, 1.6, 1.1, 480, 220, 0.85),
        new AiPersona("xian", "persona.xian.name", "persona.archetype.closed",
            1.2, 1.0, 0.5, 1.4, 1.6, 1.1, 0.7, 760, 240, 0.65),
        new AiPersona("deng", "persona.deng.name", "persona.archetype.observer",
            0.9, 1.2, 0.8, 1.0, 0.8, 0.4, 0.6, 1150, 350, 0.45),
        new AiPersona("shuang", "persona.shuang.name", "persona.archetype.defensive",
            0.6, 1.8, 0.7, 0.8, 0.5, 0.6, 0.4, 950, 300, 0.50),
        new AiPersona("ye", "persona.ye.name", "persona.archetype.volatile",
            1.4, 0.9, 1.3, 1.2, 1.2, 1.3, 1.8, 620, 420, 1.10),
        new AiPersona("yue", "persona.yue.name", "persona.archetype.balanced",
            1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.8, 800, 250, 0.65),
        new AiPersona("ling", "persona.ling.name", "persona.archetype.caller",
            1.3, 0.9, 1.7, 1.0, 0.9, 1.4, 1.0, 560, 240, 0.90),
    };

    public static AiPersona Default => All.First(p => p.Id == "yue");

    public static AiPersona Get(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? Default;

    /// <summary>同一 seed 稳定地挑 count 个不重复角色；count 大于目录时循环。</summary>
    public static IReadOnlyList<AiPersona> Pick(uint seed, int count)
    {
        var pool = All.ToList();
        var rng = new Mulberry32Random(seed);
        for (int i = pool.Count - 1; i > 0; i--)
        {
            int j = (int)(rng.NextDouble() * (i + 1));
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        var result = new List<AiPersona>(count);
        for (int i = 0; i < count; i++)
        {
            result.Add(pool[i % pool.Count]);
        }

        return result;
    }
}
