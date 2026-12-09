using System;
using System.IO;
using Tiisu.Engine.Ai;
using Xunit;

namespace Tiisu.Engine.Tests;

public sealed class SafetensorsWeightsTests
{
    [Fact]
    public void SafetensorsAndJsonDescribeSameModel()
    {
        string? root = FindRepositoryRoot();
        Assert.NotNull(root);
        string json = Path.Combine(root!, "ml", "policy_weights_v4.json");
        string safe = Path.Combine(root!, "ml", "policy_weights_v4.safetensors");
        Assert.True(File.Exists(json));
        Assert.True(File.Exists(safe));

        NeuralModelInfo? fromJson = NeuralPolicyAi.DescribeWeights(json);
        NeuralModelInfo? fromSafe = NeuralPolicyAi.DescribeWeights(safe);
        Assert.NotNull(fromJson);
        Assert.NotNull(fromSafe);
        Assert.Equal(fromJson!.Features, fromSafe!.Features);
        Assert.Equal(fromJson.Hidden, fromSafe.Hidden);
        Assert.Equal(339, fromSafe.Features);
        Assert.Equal(128, fromSafe.Hidden);
    }

    private static string? FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Tiisu.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }
}
