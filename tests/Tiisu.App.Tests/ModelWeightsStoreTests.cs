using System;
using System.IO;
using Tiisu.App.Runtime;
using Xunit;

namespace Tiisu.App.Tests;

public sealed class ModelWeightsStoreTests
{
    [Fact]
    public void Validate_AcceptsMinimalV4Shape()
    {
        string path = Path.Combine(Path.GetTempPath(), "tiisu-weights-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"features\":339,\"layers\":[{},{},{}]}");
            Assert.True(ModelWeightsStore.Validate(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Validate_RejectsWrongFeatureCountAndJunk()
    {
        string path = Path.Combine(Path.GetTempPath(), "tiisu-weights-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"features\":181,\"layers\":[{},{},{}]}");
            Assert.False(ModelWeightsStore.Validate(path));
            File.WriteAllText(path, "not json");
            Assert.False(ModelWeightsStore.Validate(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
