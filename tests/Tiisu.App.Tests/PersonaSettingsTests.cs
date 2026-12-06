using System.Linq;
using Tiisu.App.Runtime;
using Tiisu.Engine.Ai;
using Xunit;

namespace Tiisu.App.Tests;

public sealed class PersonaSettingsTests
{
    [Fact]
    public void Settings_CloneCopiesPersonaFields()
    {
        var source = new Settings
        {
            AiPersonaMode = false,
            AiSeatPersonas = new[] { "", "sun", "xian", "yue" },
            AiReactionScale = 1.25,
        };

        Settings copy = source.Clone();
        Assert.False(copy.AiPersonaMode);
        Assert.Equal(source.AiSeatPersonas, copy.AiSeatPersonas);
        Assert.Equal(1.25, copy.AiReactionScale);
        Assert.Equal("sun", copy.AiSeatPersonas[1]);
    }

    [Fact]
    public void PersonaCatalog_DefaultAndLookup()
    {
        Assert.Equal("yue", AiPersonaCatalog.Default.Id);
        Assert.Equal("sun", AiPersonaCatalog.Get("sun").Id);
        Assert.Equal("yue", AiPersonaCatalog.Get("missing").Id);
        Assert.Equal(AiPersonaCatalog.All.Count, AiPersonaCatalog.Pick(1, 8).Distinct().Count());
    }
}
