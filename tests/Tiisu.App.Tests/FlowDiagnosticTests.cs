using Tiisu.App.Runtime;
using Tiisu.Engine;
using Xunit;

namespace Tiisu.App.Tests;

/// <summary>SNAPSHOT-LTS-7：罚项诊断日志必须能还原局号、阶段、结果类型、前后分数和转账摘要。</summary>
public sealed class FlowDiagnosticTests
{
    [Fact]
    public void FlowDiagnostic_包含局号阶段前后分数和逐笔转账()
    {
        var result = new RoundResult(
            3, "flow", Array.Empty<int>(), "exhaustive",
            new[] { 49700, 49700, 48300, 49700 }, 0, 0, false)
        {
            DrawReason = "exhaustive",
            ScoresBefore = new[] { 49000, 49000, 49000, 49000 },
            Transfers = new[]
            {
                new ScoreTransfer(2, 0, 700, "未听返杠"),
                new ScoreTransfer(2, 1, 700, "未听返杠"),
            },
        };

        string line = MatchRuntime.FormatFlowDiagnostic(result, MatchPhase.HumanDiscard, 3);

        Assert.Contains("hand=3 phase=HumanDiscard kind=flow reason=exhaustive", line);
        Assert.Contains("scoresBefore=[49000,49000,49000,49000]", line);
        Assert.Contains("scores=[49700,49700,48300,49700]", line);
        Assert.Contains("transfers=[2->0:700:未听返杠; 2->1:700:未听返杠]", line);
    }
}
