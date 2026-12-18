using System.Reflection;
using Tiisu.App.Rendering;
using Tiisu.App.Runtime;
using Tiisu.App.Table;
using Tiisu.App.Ui;
using Xunit;
using Color = Tiisu.App.Rendering.Color;

namespace Tiisu.App.Tests;

/// <summary>SNAPSHOT-LTS：TableScreen 只接受当前纪元的结算；换局/换屏后旧结算不能留在覆盖层。</summary>
public sealed class TableScreenEpochTests
{
    private static readonly MethodInfo OnSessionEvent =
        typeof(TableScreen).GetMethod("OnSessionEvent", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly FieldInfo SettlementField =
        typeof(TableScreen).GetField("_settlement", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static RoundResult ResultAt(long epoch) => new(
        1, "flow", Array.Empty<int>(), "exhaustive",
        new[] { 50000, 50000, 50000, 50000 }, 0, 0, false)
    {
        RoundEpoch = epoch,
    };

    private static void Deliver(TableScreen screen, UiEvent uiEvent) =>
        OnSessionEvent.Invoke(screen, new object[] { uiEvent });

    private static RoundResult? CurrentSettlement(TableScreen screen) =>
        (RoundResult?)SettlementField.GetValue(screen);

    [Fact]
    public void 旧纪元结算事件被拒绝_新一局状态清空旧结算()
    {
        var demo = TableDemoModel.Create(1);
        TableViewModel current = demo with { Phase = "round_end", RoundEpoch = 5 };
        var screen = new TableScreen(() => current, commands: null, backToMenu: null, openSettings: null, atlas: null);

        Deliver(screen, new StateChangedEvent(current));
        var epoch5 = ResultAt(5);
        Deliver(screen, new RoundEndEvent(epoch5));
        Assert.Same(epoch5, CurrentSettlement(screen));

        // 迟到的旧纪元结算不能替换当前结算。
        Deliver(screen, new RoundEndEvent(ResultAt(4)));
        Assert.Same(epoch5, CurrentSettlement(screen));

        // 迟到的旧纪元状态也不能清掉/替换当前状态。
        current = demo with { Phase = "human_discard", RoundEpoch = 4 };
        Deliver(screen, new StateChangedEvent(current));
        Assert.Same(epoch5, CurrentSettlement(screen));

        // 同一纪元进入非结算阶段 → 清掉旧结算。
        current = demo with { Phase = "human_discard", RoundEpoch = 5 };
        Deliver(screen, new StateChangedEvent(current));
        Assert.Null(CurrentSettlement(screen));
        Deliver(screen, new RoundEndEvent(ResultAt(4)));
        Assert.Null(CurrentSettlement(screen));

        // 新纪元重新接受本局结算。
        current = demo with { Phase = "round_end", RoundEpoch = 6 };
        var epoch6 = ResultAt(6);
        Deliver(screen, new StateChangedEvent(current));
        Deliver(screen, new RoundEndEvent(epoch6));
        Assert.Same(epoch6, CurrentSettlement(screen));
    }

    [Fact]
    public void 绘制的结算必须匹配当前快照纪元()
    {
        var demo = TableDemoModel.Create(1);
        TableViewModel current = demo with { Phase = "round_end", RoundEpoch = 8 };
        var screen = new TableScreen(() => current, commands: null, backToMenu: null, openSettings: null, atlas: null);

        screen.ShowSettlement(ResultAt(7));
        screen.Draw(new NullCanvas(), 0);
        Assert.Equal(0f, screen.SettlementOverlay.NextRoundBounds.W);

        screen.ShowSettlement(ResultAt(8));
        screen.Draw(new NullCanvas(), 0);
        Assert.True(screen.SettlementOverlay.NextRoundBounds.W > 0f);
    }

    private sealed class NullCanvas : ICanvas
    {
        public void Save() { }
        public void Restore() { }
        public void Translate(float dx, float dy) { }
        public void Scale(float factor) { }
        public void RotateDegrees(float degrees) { }
        public void ClipRect(RectF r) { }
        public void ConcatPerspective(in PerspectiveCamera camera) { }
        public void Clear(Color c) { }
        public void FillRect(RectF r, Color c) { }
        public void FillRoundRect(RectF r, float radius, Color c) { }
        public void StrokeRoundRect(RectF r, float radius, Color c, float width) { }
        public void FillLinearGradient(RectF r, float radius, Color top, Color bottom, bool horizontal = false) { }
        public void FillPolygon(IReadOnlyList<CanvasPoint> points, Color c) { }
        public void FillPolygonGradient(IReadOnlyList<CanvasPoint> points, Color top, Color bottom) { }
        public void StrokePolygon(IReadOnlyList<CanvasPoint> points, Color c, float width) { }
        public void FillShadow(RectF r, float radius, float blur, Color c) { }
        public void FillCircle(float cx, float cy, float radius, Color c) { }
        public void DrawText(string text, RectF box, Color c, TextStyle style) { }
        public float MeasureText(string text, TextStyle style) => 0f;
        public void DrawTile(string tileId, RectF dst, float alpha = 1f) { }
    }
}
