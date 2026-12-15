using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Tiisu.Engine.Ai;

/// <summary>
/// 冻结 7Neuu v4 logit + 每个角色的小残差头。
/// 残差头缺失/损坏时返回 -1，调用方回退 v4。
/// </summary>
public static class PersonaResidualAi
{
    private sealed class Weights
    {
        public int Features { get; init; }
        public int Hidden { get; init; }
        public float[] Mean { get; init; } = Array.Empty<float>();
        public float[] Std { get; init; } = Array.Empty<float>();
        public float[] L1 { get; init; } = Array.Empty<float>();
        public float[] B1 { get; init; } = Array.Empty<float>();
        public float[] L2 { get; init; } = Array.Empty<float>();
        public float[] B2 { get; init; } = Array.Empty<float>();
        public float[] L3 { get; init; } = Array.Empty<float>();
        public float[] B3 { get; init; } = Array.Empty<float>();
    }

    private static readonly ConcurrentDictionary<string, Weights?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>返回弃牌下标；无权重/损坏返回 -1。</summary>
    public static int ChooseDiscard(AiDecisionContext ctx, string residualPath, string? v4WeightsPath = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        Weights? weights = Load(residualPath);
        if (weights is null)
        {
            return -1;
        }

        var picks = NeuralPolicyAi.ScoreDiscards(ctx, v4WeightsPath);
        if (picks.Count == 0)
        {
            return -1;
        }

        float[] features = NeuralPolicyAi.BuildPolicyFeatures(ctx);
        if (features.Length != weights.Features)
        {
            return -1;
        }

        float[] residual = Forward(weights, features);
        int best = 0;
        double bestScore = double.NegativeInfinity;
        for (int i = 0; i < picks.Count; i++)
        {
            int tile = picks[i].Tile.Index;
            double score = picks[i].Logit + (tile is >= 0 and < 34 ? residual[tile] : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        return picks[best].Index;
    }

    private static float[] Forward(Weights w, float[] features)
    {
        var x = new float[w.Features];
        for (int i = 0; i < x.Length; i++)
        {
            float std = i < w.Std.Length && w.Std[i] > 1e-6f ? w.Std[i] : 1f;
            float mean = i < w.Mean.Length ? w.Mean[i] : 0f;
            x[i] = (features[i] - mean) / std;
        }

        var h1 = Dense(w.L1, w.B1, x, w.Hidden);
        Relu(h1);
        var h2 = Dense(w.L2, w.B2, h1, w.Hidden);
        Relu(h2);
        return Dense(w.L3, w.B3, h2, 34);
    }

    private static float[] Dense(float[] w, float[] b, float[] x, int output)
    {
        var y = new float[output];
        int input = x.Length;
        for (int o = 0; o < output; o++)
        {
            double sum = b.Length > o ? b[o] : 0;
            int offset = o * input;
            for (int i = 0; i < input; i++)
            {
                sum += w[offset + i] * x[i];
            }

            y[o] = (float)sum;
        }

        return y;
    }

    private static void Relu(float[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] < 0)
            {
                values[i] = 0;
            }
        }
    }

    private static Weights? Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string full = Path.GetFullPath(path);
        return Cache.GetOrAdd(full, static p => TryLoad(p));
    }

    private static Weights? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            JsonNode? node = JsonNode.Parse(File.ReadAllText(path));
            if (node is not JsonObject obj || obj["layers"] is not JsonArray layers || layers.Count < 3)
            {
                return null;
            }

            var w = new Weights
            {
                Features = (int?)obj["features"] ?? 339,
                Hidden = (int?)obj["hidden"] ?? 64,
                Mean = ReadVector(obj["feature_mean"]),
                Std = ReadVector(obj["feature_std"]),
                L1 = ReadMatrix(layers[0]!["w"]),
                B1 = ReadVector(layers[0]!["b"]),
                L2 = ReadMatrix(layers[1]!["w"]),
                B2 = ReadVector(layers[1]!["b"]),
                L3 = ReadMatrix(layers[2]!["w"]),
                B3 = ReadVector(layers[2]!["b"]),
            };

            bool valid = w.Features > 0 && w.Hidden > 0
                && w.L1.Length == w.Hidden * w.Features
                && w.B1.Length == w.Hidden
                && w.L2.Length == w.Hidden * w.Hidden
                && w.B2.Length == w.Hidden
                && w.L3.Length == 34 * w.Hidden
                && w.B3.Length == 34;
            return valid ? w : null;
        }
        catch
        {
            return null;
        }
    }

    private static float[] ReadVector(JsonNode? node) =>
        (node as JsonArray)?.Select(v => (float)(double?)v!).ToArray() ?? Array.Empty<float>();

    private static float[] ReadMatrix(JsonNode? node)
    {
        if (node is not JsonArray rows || rows.Count == 0)
        {
            return Array.Empty<float>();
        }

        int cols = (rows[0] as JsonArray)?.Count ?? 0;
        var flat = new float[rows.Count * cols];
        int k = 0;
        foreach (var row in rows)
        {
            foreach (var value in (JsonArray)row!)
            {
                flat[k++] = (float)(double?)value!;
            }
        }

        return flat;
    }
}
