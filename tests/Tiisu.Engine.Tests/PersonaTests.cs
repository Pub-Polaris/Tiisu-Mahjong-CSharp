using System.Linq;
using Tiisu.Engine.Ai;
using Xunit;

namespace Tiisu.Engine.Tests;

public sealed class PersonaTests
{
    [Fact]
    public void Catalog_HasUniqueStableIds()
    {
        var ids = AiPersonaCatalog.All.Select(p => p.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(AiPersonaCatalog.All, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.NameKey));
            Assert.InRange(p.Tempo, AiPersona.Min, AiPersona.Max);
            Assert.InRange(p.BaseReactionMs, 120, 1600);
        });
    }

    [Fact]
    public void Catalog_AllPersonasAppearAcrossSeeds()
    {
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        for (uint seed = 0; seed < 1000; seed++)
        {
            foreach (var persona in AiPersonaCatalog.Pick(seed, 3))
            {
                seen.Add(persona.Id);
            }
        }

        Assert.Equal(AiPersonaCatalog.All.Count, seen.Count);
    }

    [Fact]
    public void Lineup_SameSeedSamePersonas_NoDuplicateAiSeats()
    {
        var a = AiLineup.FromWeights(new[] { 30, 45, 20, 5 }, 42);
        var b = AiLineup.FromWeights(new[] { 30, 45, 20, 5 }, 42);
        Assert.Equal(a.Personas.Select(p => p.Id), b.Personas.Select(p => p.Id));
        var aiIds = a.Personas.Skip(1).Select(p => p.Id).ToArray();
        Assert.Equal(aiIds.Length, aiIds.Distinct().Count());
    }

    [Fact]
    public void Lineup_HumanSeatGetsDefaultPersona()
    {
        var lineup = AiLineup.FromWeights(
            new[] { 30, 45, 20, 5 }, 7, lockSeat: null, humanSeats: new[] { true, false, false, false });
        Assert.Equal(AiPersonaCatalog.Default.Id, lineup.Personas[0].Id);
        Assert.Contains(lineup.Personas[1].Id, AiPersonaCatalog.All.Select(p => p.Id));
    }

    [Fact]
    public void Pacing_IsDeterministicAndBounded()
    {
        var persona = AiPersonaCatalog.Get("sun");
        int a = AiPacing.ComputeReactionMs(persona, 0.5, 40, 1, 99, 2, 3);
        int b = AiPacing.ComputeReactionMs(persona, 0.5, 40, 1, 99, 2, 3);
        Assert.Equal(a, b);
        Assert.InRange(a, AiPacing.MinReactionMs, AiPacing.MaxReactionMs);
        Assert.Contains(AiPacing.Band(a), new[] { "fast", "normal", "slow" });
    }

    [Fact]
    public void Pacing_HigherPressureMeansLongerReaction()
    {
        var persona = AiPersonaCatalog.Get("shuang");
        int calm = AiPacing.ComputeReactionMs(persona, 0.0, 40, 1, 7, 2, 3);
        int pressured = AiPacing.ComputeReactionMs(persona, 1.0, 40, 1, 7, 2, 3);
        Assert.True(pressured > calm);
    }

    [Fact]
    public void Pressure_ReactsToPublicPaceAndCalls()
    {
        var pressure = new TablePressure();
        pressure.ObserveReaction(0, 300, 1.5);
        Assert.True(pressure[1] > 0);
        double before = pressure[1];
        pressure.ObserveCall(0);
        Assert.True(pressure[1] > before);
        pressure.Reset();
        Assert.Equal(0, pressure[1]);
    }
}
