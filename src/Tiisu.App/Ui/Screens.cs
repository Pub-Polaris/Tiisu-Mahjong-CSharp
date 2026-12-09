using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using Tiisu.App.Assets;
using Tiisu.App.Rendering;
using Tiisu.App.Runtime;
using Tiisu.Localization;
using Tiisu.Core;
using Tiisu.App.Table;
using Color = Tiisu.App.Rendering.Color;

namespace Tiisu.App.Ui;

/// <summary>
/// 牌桌屏：1400×1400 方形画布，布局由 Yoga 计算，绘制走 TableSceneSkia。
/// 中央板 400×400，四家牌河 7 列 × 5 行（单格 50×68）。
/// 数据来自 <see cref="GameSession.LatestSnapshot"/>（不可变快照）；点击手牌投递 <see cref="GameCommand.Discard"/>。
/// 不带会话时（<c>--render-*</c> 预览）退回演示快照。
/// </summary>
public sealed class TableScreen : Screen
{
    private readonly TableLayoutSpec _layout = new();
    private readonly TableSceneSkia _scene2d = new();
    private ITableScene _scene;
    private readonly SettlementOverlay _overlay = new();
    private readonly ActionBar _actionBar = new();
    private readonly LayoutEditor _editor;
    private readonly Func<TableViewModel> _snapshot;
    private readonly Action<GameCommand>? _commands;
    private readonly Action? _backToMenu;
    private readonly Action? _openSettings;
    private readonly ISoundEffects? _sound;
    /// <summary>结算覆盖层：左侧直接画和牌者手牌，右侧只给结果；多人和牌可翻页。</summary>
    private RoundResult? _settlement;
    private bool _settlementHidden;

    private int _hover = -1;
    private int _lastHandCount = -1;
    private int _lastDiscardTotal = -1;
    private int _lastMeldTotal = -1;
    private string _lastPhase = string.Empty;
    private int _lastTenpaiCount;
    private string _lastRoundLabel = string.Empty;

    /// <summary>报听待弃状态：点「报听」后，下一张手牌 = 打出并完成报听。</summary>
    private bool _callArmed;
    private Action? _confirmAction;
    private string _confirmLabel = string.Empty;
    private DateTime _confirmUntil;
    private bool _pauseMenu;
    private int _pauseFocus;
    private RectF _pauseResume;
    private RectF _pauseSettings;
    private RectF _pauseMainMenu;
    private RectF _pausePanel;
    private float _pauseX = float.NaN;
    private float _pauseY = float.NaN;
    private bool _pauseDragging;
    private float _pauseDragOffsetX;
    private float _pauseDragOffsetY;
    private bool _nextRoundRequested;

    /// <summary>长考秒数（0 = 关闭）；到点自动摸切 / 自动过吃碰杠。</summary>
    private readonly int _thinkSeconds;
    private DateTime _humanPhaseSince;
    private bool _humanPhaseTracked;
    private double _thinkLeft = -1;

    /// <summary>牌山查看器：按住右下角按钮时显示，松开恢复牌桌。</summary>
    private bool _wallHeld;
    private readonly bool _showWallButton;

    private RectF WallButtonRect => new(CanvasWidth - 176, CanvasHeight - 108, 156, 48);

    /// <summary>演示快照只建一次；渲染每帧反复取，不能每帧重建整套 SeatView。</summary>
    private static readonly Lazy<TableViewModel> DemoSnapshot = new(() => TableDemoModel.Create(1));

    /// <summary>演示快照（<c>--render-table</c> / <c>--render-screen table</c> 用）。</summary>
    public TableScreen(TileAtlas? atlas)
        : this(() => DemoSnapshot.Value, null, null, null, atlas)
    {
    }

    /// <summary>演示快照 + 指定观感（<c>--render-25d</c> 用）。</summary>
    public TableScreen(TileAtlas? atlas, TableRenderStyle renderStyle)
        : this(() => DemoSnapshot.Value, null, null, null, atlas, renderStyle)
    {
    }

    /// <summary>正式牌桌：只读会话快照 + 投递命令。</summary>
    public TableScreen(GameSession session, TileAtlas? atlas, Action? backToMenu = null,
        Action? openSettings = null, TableRenderStyle renderStyle = TableRenderStyle.Flat, Settings? settings = null,
        ISoundEffects? sound = null)
        : this(() => session.LatestSnapshot, session.Post, backToMenu, openSettings, atlas, renderStyle, settings, sound)
    {
        session.UiEvent += OnSessionEvent;
    }

    /// <summary>兼容旧调用：不带设置页回调。</summary>
    public TableScreen(GameSession session, TileAtlas? atlas, Action? backToMenu,
        TableRenderStyle renderStyle, Settings? settings = null)
        : this(session, atlas, backToMenu, null, renderStyle, settings)
    {
    }

    /// <summary>兼容旧调用：不带设置页回调。</summary>
    public TableScreen(Func<TableViewModel> snapshot, Action<GameCommand>? commands, Action? backToMenu,
        TileAtlas? atlas, TableRenderStyle renderStyle = TableRenderStyle.Flat, Settings? settings = null)
        : this(snapshot, commands, backToMenu, null, atlas, renderStyle, settings)
    {
    }

    /// <summary>自检 / 预览用：直接给快照与命令通道（不订阅会话事件）。</summary>
    public TableScreen(Func<TableViewModel> snapshot, Action<GameCommand>? commands, Action? backToMenu = null,
        Action? openSettings = null, TileAtlas? atlas = null, TableRenderStyle renderStyle = TableRenderStyle.Flat,
        Settings? settings = null, ISoundEffects? sound = null)
        : base("table")
    {
        _snapshot = snapshot;
        _commands = commands;
        _backToMenu = backToMenu;
        _openSettings = openSettings;
        _sound = sound;
        _thinkSeconds = Math.Max(0, settings?.ThinkSeconds ?? 0);
        _showWallButton = settings?.ShowWallViewer ?? false;
        _scene2d.Style = renderStyle;
    _scene = _scene2d;

        YogaTableLayout.Apply(_layout);

        // 启动时应用自定义布局（文件不存在 / 损坏 → 保持默认，不崩）。
        CustomLayoutStore.Load(_layout);
        _editor = new LayoutEditor(_layout);
    }

    /// <summary>长考：人类回合倒计时，到点自动摸切（打刚摸到的牌）/ 自动过吃碰杠。</summary>
    public override void Update(double dt)
    {
        base.Update(dt);

        if (_nextRoundRequested && _snapshot().Phase != "round_end")
        {
            _nextRoundRequested = false;
        }
        var vm = _snapshot();
        bool human = vm.Phase is "human_discard" or "human_meld" or "human_ron";
        if (_confirmAction is not null && (!human || DateTime.UtcNow > _confirmUntil))
        {
            _confirmAction = null;
        }

        if (!human)
        {
            _humanPhaseTracked = false;
            _thinkLeft = -1;
            return;
        }

        if (!_humanPhaseTracked)
        {
            _humanPhaseTracked = true;
            _humanPhaseSince = DateTime.UtcNow;
        }

        if (_thinkSeconds <= 0)
        {
            _thinkLeft = -1;
            return;
        }

        double left = _thinkSeconds - (DateTime.UtcNow - _humanPhaseSince).TotalSeconds;
        _thinkLeft = Math.Max(0, left);
        if (left <= 0)
        {
            _humanPhaseTracked = false;
            _thinkLeft = -1;
            AutoAct(vm);
        }
    }

    private void AutoAct(TableViewModel vm)
    {
        if (vm.Phase is "human_meld" or "human_ron")
        {
            _commands?.Invoke(GameCommand.Pass());
            return;
        }

        if (vm.Phase != "human_discard" || vm.Seats.Count == 0)
        {
            return;
        }

        var hand = vm.Seats[0].Hand;
        int idx = -1;
        if (!string.IsNullOrEmpty(vm.DrawnTileId))
        {
            for (int i = hand.Count - 1; i >= 0; i--)
            {
                if (hand[i].Id == vm.DrawnTileId)
                {
                    idx = i;
                    break;
                }
            }
        }

        if (idx < 0)
        {
            idx = hand.Count - 1;
        }

        if (idx >= 0)
        {
            _commands?.Invoke(GameCommand.Discard(idx));
        }
    }

    /// <summary>右下角「骰子」按钮：按住显示本局的定庄骰 / 切牌骰与开局位，松开立刻回牌桌（不显示牌山，避免作弊）。</summary>
    private void DrawDiceViewer(ICanvas c, TableViewModel vm)
    {
        // 推倒胡：右下角常驻规则提示（无役 / 无点数 / 只记胜负）。
        if (vm.Ruleset == Ruleset.TuidaoHu)
        {
            c.DrawText(L.T("app.ui.table.tuidaohuHint"),
                new RectF(CanvasWidth - 470, CanvasHeight - 140, 450, 22),
                Color.Rgb(196, 168, 96), new TextStyle(13, Center: false, Right: true));
        }

        if (!_showWallButton)
        {
            return;
        }

        var btn = WallButtonRect;
        c.FillRoundRect(btn, 10, Color.Rgb(28, 40, 36).WithAlpha((byte)(_wallHeld ? 245 : 200)));
        c.StrokeRoundRect(btn, 10, _wallHeld ? Color.Rgb(242, 201, 76) : Color.Rgb(90, 110, 98), 1.2f);
        c.DrawText(L.T("app.ui.table.dice"), new RectF(btn.X, btn.Y + 4, btn.W, 22), Color.Rgb(226, 236, 228),
            new TextStyle(15, Bold: true, Center: true));
        c.DrawText(L.T("app.ui.table.holdToView"), new RectF(btn.X, btn.Y + 26, btn.W, 18), Color.Rgb(150, 168, 158),
            new TextStyle(11, Center: true));

        if (!_wallHeld)
        {
            return;
        }

        var panel = new RectF(220, CanvasHeight / 2f - 110, CanvasWidth - 440, 220);
        c.FillRoundRect(panel, 14, Color.Black.WithAlpha((byte)236));
        c.StrokeRoundRect(panel, 14, Color.Rgb(242, 201, 76), 1.4f);

        float x = panel.X + 26;
        float width = panel.W - 52;
        float y = panel.Y + 22;
        c.DrawText(L.T("app.ui.table.dicePanelTitle"), new RectF(x, y, width, 26), Color.Rgb(242, 201, 76),
            new TextStyle(18, Bold: true, Center: false));
        y += 40;
        c.DrawText(vm.DiceDealerText ?? L.T("app.ui.table.diceDealerFallback"),
            new RectF(x, y, width, 24), Color.Rgb(226, 236, 228), new TextStyle(16, Center: false));
        y += 34;
        c.DrawText(vm.DiceCutText ?? L.T("app.ui.table.diceCutFallback"),
            new RectF(x, y, width, 24), Color.Rgb(226, 236, 228), new TextStyle(16, Center: false));
        y += 34;
        c.DrawText(L.T("app.ui.table.diceReleaseHint"), new RectF(x, y, width, 22), Color.Rgb(150, 168, 158),
            new TextStyle(12, Center: false));
    }
    /// <summary>布局编辑器（F2）。自检 / 出图直接驱动它。</summary>
    public LayoutEditor Editor => _editor;

    /// <summary>从菜单按 F2 进来：退出编辑器时回菜单，不把玩家丢在空牌桌上。</summary>
    private bool _returnToMenuAfterEditor;

    /// <summary>菜单里按 F2 的入口：切到牌桌并直接进入布局编辑态。</summary>
    public void OpenEditorForLayout()
    {
        _returnToMenuAfterEditor = true;
        _editor.Enter();
    }

    private void LeaveEditorIfTemporary()
    {
        if (!_returnToMenuAfterEditor)
        {
            return;
        }

        _returnToMenuAfterEditor = false;
        _backToMenu?.Invoke();
    }

    /// <summary>结算覆盖层（自检用：翻页按钮 / 当前和牌者）。</summary>
    internal SettlementOverlay SettlementOverlay => _overlay;

    /// <summary>无窗口自检：直接把一份局末结果交给结算层。</summary>
    public void ShowSettlement(RoundResult result)
    {
        _settlement = result;
        _settlementHidden = false;
    }

    private void OnSessionEvent(UiEvent uiEvent)
    {
        switch (uiEvent)
        {
            case RoundEndEvent end:
                _settlement = end.Result;
                _settlementHidden = false;
                break;
            case StateChangedEvent changed when changed.Snapshot.Phase is not ("round_end" or "match_over"):
                _settlement = null;
                _settlementHidden = false;
                break;
        }
    }

    public override float CanvasWidth => _layout.CanvasW;

    public override float CanvasHeight => _layout.CanvasH;

    public override Color Background => Color.Rgb(20, 30, 24);

    public override void Draw(ICanvas c, double time)
    {
        using var perfFrame = PerfProbe.Measure("ui.frame");
        var vm = _snapshot();
        if (vm.Phase is "round_end" or "match_over" && _settlement is { } settlement && !_settlementHidden)
        {
            // 结算层直接用牌面画和牌者的手牌（不再渲染牌桌缩略图）。
            _overlay.Draw(c, settlement, vm, _layout);
            _editor.Draw(c);
            return;
        }

        _scene.Draw(c, vm, _layout, _hover, time);
        if (_callArmed && vm.Phase != "human_discard")
        {
            _callArmed = false;
        }

        _actionBar.Build(vm, _layout);
        _actionBar.DrawTenpai(c, vm, _layout);
        _actionBar.Draw(c, time);

        // 只保留禁和这类硬提示；错和提醒已移除。
        if (!string.IsNullOrEmpty(vm.WinHint))
        {
            var bar = _layout.ActionBarRect;
            var hint = new RectF(bar.CenterX - 260, bar.Y - 30, 520, 24);
            c.DrawText(UiText.Tr(vm.WinHint), hint, Color.Rgb(255, 176, 64), new TextStyle(16, Bold: true, Center: true));
        }

        if (_confirmAction is not null)
        {
            var bar = _layout.ActionBarRect;
            var rect = new RectF(bar.CenterX - 210, bar.Y - 70, 420, 34);
            c.FillRoundRect(rect, 10, Color.Rgb(60, 38, 24).WithAlpha(238));
            c.StrokeRoundRect(rect, 10, Color.Rgb(255, 176, 64), 1.4f);
            c.DrawText(L.T("app.ui.table.confirmAgain", ("label", _confirmLabel)), rect,
                Color.Rgb(255, 220, 160), new TextStyle(16, Bold: true, Center: true));
        }

        PlayCues(vm);
        DrawHud(c, vm);

        if (PerfProbe.Enabled)
        {
            PerfProbe.Tick();
            c.DrawText(PerfProbe.HudText(),
                new RectF(CanvasWidth - 620, 12, 600, 20), Color.Rgb(255, 210, 120),
                new TextStyle(13, Center: false, Right: true));
        }

        // 长考倒计时（设置里配了秒数才显示）。
        if (_thinkLeft >= 0 && _thinkSeconds > 0)
        {
            var bar = _layout.ActionBarRect;
            c.DrawText(L.T("app.ui.table.think") + " " + ((int)Math.Ceiling(_thinkLeft)).ToString(CultureInfo.InvariantCulture) + "s",
                new RectF(bar.Right - 170, bar.Y - 30, 170, 24), Color.Rgb(200, 214, 202),
                new TextStyle(15, Center: false, Right: true));
        }

        DrawDiceViewer(c, vm);
        _editor.Draw(c);
        if (_pauseMenu)
        {
            DrawPauseMenu(c);
        }
    }

    /// <summary>左上角「菜单」按钮（点击即回菜单，不必依赖 ESC）。</summary>
    private RectF MenuButtonRect => new(_layout.HudRect.X + 6, _layout.HudRect.Y + 4, 96, _layout.HudRect.H - 8);

    private void DrawHud(ICanvas c, TableViewModel vm)
    {
        // 左上：可点击的「菜单」按钮 + 快捷键提示
        var btn = MenuButtonRect;
        c.FillRoundRect(btn, 9, Color.Rgb(28, 40, 36).WithAlpha(235));
        c.StrokeRoundRect(btn, 9, Color.Rgb(96, 122, 108), 1.3f);
        c.DrawText(L.T("app.ui.table.menu"), btn, Color.Rgb(236, 242, 232), new TextStyle(18, Bold: true, Center: true));
        c.DrawText("M / ESC",
            new RectF(btn.Right + 10, btn.Y + 8, 90, 20),
            Color.Rgb(170, 186, 172), new TextStyle(14, Center: false));

        // 起和线 / 当前和形赋：让「够不够和」成为常驻信息，而不是灰按钮。
        if (vm.BaseFu > 0)
        {
            var fuBox = new RectF(_layout.CanvasW - 206, 58, 190, 32);
            string fuText;
            Color fuColor;
            if (vm.WinShape)
            {
                int fu = vm.WinFu ?? 0;
                fuText = L.T("app.ui.table.fuProgress", ("fu", fu), ("threshold", vm.WinThresholdFu));
                fuColor = fu >= vm.WinThresholdFu ? Color.Rgb(242, 201, 76) : Color.Rgb(240, 150, 140);
            }
            else
            {
                fuText = L.T("app.ui.table.baseFu", ("fu", vm.BaseFu));
                fuColor = Color.Rgb(174, 198, 184);
            }

            c.FillRoundRect(fuBox, 9, Color.Black.WithAlpha(150));
            c.StrokeRoundRect(fuBox, 9, Color.Rgb(110, 144, 126).WithAlpha(150), 1.0f);
            c.DrawText(fuText, fuBox, fuColor, new TextStyle(15, Bold: vm.WinShape, Center: true));

            // 和形时给出当前牌型；不是和形时只保留起和线，避免提前泄露。
            if (vm.WinShape && vm.WinYakuNames.Count > 0)
            {
                string names = string.Join(" · ", vm.WinYakuNames.Take(3).Select(n => UiText.Tr(n)));
                c.DrawText(L.T("app.ui.table.pattern") + " " + names,
                    new RectF(_layout.CanvasW - 300, 96, 284, 22),
                    Color.Rgb(190, 214, 202), new TextStyle(13, Center: false, Right: true));
            }
        }

        // 顶部中央：提示消息（和牌 / 流局 / 窗口提示）
        if (!string.IsNullOrEmpty(vm.Message))
        {
            var box = new RectF(_layout.CanvasW / 2f - 330, 18, 660, 38);
            c.FillRoundRect(box, 10, Color.Rgb(0, 0, 0).WithAlpha(150));
            c.DrawText(UiText.Tr(vm.Message), box, Color.Rgb(255, 228, 120), new TextStyle(17, Bold: true));
        }

        // 报听待弃：点一张手牌打出即完成报听（无二次确认）。
        if (_callArmed)
        {
            var box = new RectF(_layout.CanvasW / 2f - 300, 62, 600, 34);
            c.FillRoundRect(box, 10, Color.Rgb(96, 62, 12).WithAlpha(220));
            c.StrokeRoundRect(box, 10, Color.Rgb(255, 206, 120).WithAlpha(180), 1.2f);
            c.DrawText(L.T("app.ui.table.callArmed"), box,
                Color.Rgb(255, 240, 200), new TextStyle(16, Bold: true));
        }

        // 已报听 / 禁和状态
        string status = vm.IsCalled ? L.T("app.ui.table.called") : vm.WinBanned ? L.T("app.ui.table.winBanned") : string.Empty;
        if (status.Length > 0)
        {
            var box = new RectF(_layout.CanvasW - 190, 18, 166, 34);
            c.FillRoundRect(box, 10, Color.Rgb(0, 0, 0).WithAlpha(150));
            c.DrawText(status, box, vm.IsCalled ? Color.Rgb(255, 226, 140) : Color.Rgb(240, 150, 140),
                new TextStyle(16, Bold: true));
        }
    }

    private static string ActionLine(TableViewModel vm)
    {
        if (vm.Phase == "match_over")
        {
            return L.T("app.ui.table.matchOverHint");
        }

        if (vm.Phase == "round_end")
        {
            return L.T("app.ui.table.roundEndHint");
        }

        var parts = new List<string>();

        // 按钮优先级（与 Web 侧一致）：杠 > 和 > 碰 > 吃 > 过
        if ((vm.Actions & HumanAction.Kan) != 0)
        {
            parts.Add(L.T("app.ui.table.hint.kan"));
        }

        if ((vm.Actions & HumanAction.Tsumo) != 0)
        {
            parts.Add(L.T("app.ui.table.hint.win"));
        }
        else if ((vm.Actions & HumanAction.Ron) != 0)
        {
            parts.Add(L.T("app.ui.table.hint.ron"));
        }

        if ((vm.Actions & HumanAction.Pon) != 0)
        {
            parts.Add(L.T("app.ui.table.hint.pon"));
        }

        if ((vm.Actions & HumanAction.Chi) != 0)
        {
            parts.Add(vm.ActionLabels.Count > 1 ? L.T("app.ui.table.hint.chiMultiple") : L.T("app.ui.table.hint.chi"));
        }

        if ((vm.Actions & HumanAction.Pass) != 0)
        {
            parts.Add(L.T("app.ui.table.hint.pass"));
        }

        if ((vm.Actions & HumanAction.Flow) != 0)
        {
            parts.Add(L.T("app.ui.table.hint.draw"));
        }

        if ((vm.Actions & HumanAction.Discard) != 0)
        {
            parts.Add(L.T("app.ui.table.hint.discard"));
        }

        return string.Join("   ", parts);
    }

    public override bool OnPointerMove(float x, float y)
    {
        if (_pauseMenu)
        {
            if (_pauseDragging)
            {
                float w = CanvasWidth;
                float h = CanvasHeight;
                _pauseX = Math.Clamp(x - _pauseDragOffsetX, 0, Math.Max(0, w - _pausePanel.W));
                _pauseY = Math.Clamp(y - _pauseDragOffsetY, 0, Math.Max(0, h - _pausePanel.H));
            }

            return true;
        }

        if (_editor.Active)
        {
            _editor.PointerMove(x, y);
            return true;
        }

        if (_snapshot().Phase is "round_end" or "match_over")
        {
            _hover = -1;
            if (_settlement is not { } end || _settlementHidden)
            {
                return false;
            }

            if (!end.MatchOver && _overlay.SetNextRoundPointer(x, y))
            {
                return true;
            }

            return _overlay.SetPointer(x, y, end);
        }

        if (_actionBar.HitTest(x, y) is not null)
        {
            _actionBar.SetPointer(x, y);
            _hover = -1;
            return true;
        }

        _actionBar.ClearPointer();
        _hover = HitTest(x, y);
        return _hover >= 0;
    }

    public override bool OnPointerDown(float x, float y)
    {
        if (_pauseMenu)
        {
            if (_pausePanel.Contains(x, y)
                && !_pauseResume.Contains(x, y)
                && !_pauseSettings.Contains(x, y)
                && !_pauseMainMenu.Contains(x, y))
            {
                _pauseDragging = true;
                _pauseDragOffsetX = x - _pausePanel.X;
                _pauseDragOffsetY = y - _pausePanel.Y;
            }

            return true;
        }

        if (_editor.Active)
        {
            return _editor.PointerDown(x, y);
        }

        if (WallButtonRect.Contains(x, y) && _showWallButton)
        {
            _wallHeld = true;
            return true;
        }

        return false;
    }

    public override bool OnPointerUp(float x, float y)
    {
        if (_pauseDragging)
        {
            _pauseDragging = false;
            return true;
        }

        if (_wallHeld)
        {
            _wallHeld = false;
            return true;
        }

        if (!_editor.Active)
        {
            return false;
        }

        _editor.PointerUp();
        return true;
    }

    public override bool OnWheel(float x, float y, int delta, bool shift)
    {
        if (!_editor.Active || delta == 0)
        {
            return false;
        }

        // 滚轮上滚放大，下滚缩小；Shift 只改高度（都以左上角为锚）。
        _editor.ScaleBy(delta > 0 ? 1.1f : 1f / 1.1f, shift);
        return true;
    }

    public override bool OnClick(float x, float y)
    {
        if (_editor.Active)
        {
            return true;
        }

        if (_pauseMenu)
        {
            if (MenuButtonRect.Contains(x, y))
            {
                _pauseMenu = false;
                return true;
            }

            return HandlePauseClick(x, y);
        }

        // 左上角「菜单」按钮：打开局内暂停菜单。
        if (MenuButtonRect.Contains(x, y))
        {
            _pauseMenu = true;
            _pauseFocus = 0;
            return true;
        }

        if (_snapshot().Phase is "round_end" or "match_over")
        {
            // 「为什么和？」：只切换结算 footer 的解释，不影响下一家/下一局。
            if (_settlement is { } whyResult && !_settlementHidden && _overlay.HitWhy(x, y))
            {
                _overlay.ToggleWhy();
                return true;
            }

            // 多人和牌：点右上角「下一家 ▶」翻到下一位的和牌详情。
            if (_settlement is { } settled && !_settlementHidden && _overlay.HitNextButton(x, y, settled))
            {
                _overlay.Step(settled, 1);
                return true;
            }

            // 鼠标「下一局」按钮（防连点）。
            if (_settlement is { } endResult && !_settlementHidden && !endResult.MatchOver
                && _overlay.HitNextRound(x, y))
            {
                if (!_nextRoundRequested)
                {
                    _nextRoundRequested = true;
                    _commands?.Invoke(GameCommand.NextRound());
                }

                return true;
            }

            return false;
        }

        var button = _actionBar.HitTest(x, y);
        if (button is not null)
        {
            ActivateButton(button, _snapshot());
            return true;
        }

        int index = HitTest(x, y);
        if (index < 0 || _commands is null)
        {
            return index >= 0;
        }

        if (_callArmed)
        {
            // 报听待弃：这张牌就是宣言时打出的牌。
            _callArmed = false;
            _commands(GameCommand.DeclareCall(index));
            return true;
        }

        _commands(GameCommand.Discard(index));
        return true;
    }

    /// <summary>副露类型全集（与引擎 <c>MeldType.Wire()</c> 一致），<c>--check-voices</c> 逐行核对用。</summary>
    public static readonly string[] MeldTypes = { "pon", "chi", "minkan", "ankan", "kakan" };

    /// <summary>副露类型 → 语音名：吃 / 碰 / 杠。暗杠、明杠、加杠都播「杠」。</summary>
    public static string VoiceForMeld(string type) => type switch
    {
        "ankan" or "minkan" or "kakan" => "gang",
        "chi" => "chi",
        _ => "peng",
    };

    /// <summary>最新一组副露 → 语音名（吃 / 碰 / 杠）。</summary>
    private static string NewestMeldVoice(TableViewModel vm)
    {
        foreach (var seat in vm.Seats)
        {
            if (seat.Melds.Count == 0)
            {
                continue;
            }

            return VoiceForMeld(seat.Melds[^1].Type);
        }

        return "peng";
    }

    /// <summary>按快照差异播报音效（不做精确事件对齐，够用且不会漏）。</summary>
    private void PlayCues(TableViewModel vm)
    {
        if (vm.Seats.Count == 0)
        {
            return;
        }

        int hand = vm.Seats[0].Hand.Count;
        int discards = 0;
        int melds = 0;
        foreach (var seat in vm.Seats)
        {
            discards += seat.Discards.Count;
            melds += seat.Melds.Count;
        }

        if (_lastHandCount >= 0 && hand > _lastHandCount)
        {
            _sound?.Play(SoundEffects.Cue.Draw);
        }

        if (_lastDiscardTotal >= 0 && discards > _lastDiscardTotal)
        {
            _sound?.Play(SoundEffects.Cue.Discard);
        }

        if (_lastMeldTotal >= 0 && melds > _lastMeldTotal)
        {
            _sound?.Play(SoundEffects.Cue.Call);
            _sound?.PlayVoice(NewestMeldVoice(vm));
        }

        if (_lastPhase != vm.Phase && vm.Phase is "round_end" or "match_over")
        {
            bool won = _settlement is { Details.Count: > 0 };
            _sound?.Play(won ? SoundEffects.Cue.Win : SoundEffects.Cue.Flow);
            if (_settlement is { Details.Count: > 0 } settled)
            {
                _sound?.PlayVoice(settled.Details[0].SelfDraw ? "zimo" : "ronghe");
            }
            else
            {
                _sound?.PlayVoice("liuju");
            }
        }

        if (_lastRoundLabel.Length > 0 && !string.Equals(_lastRoundLabel, vm.RoundLabel, StringComparison.Ordinal)
            && vm.Phase is "human_discard" or "human_meld" or "human_ron")
        {
            _sound?.Play(SoundEffects.Cue.Deal);
        }

        _lastRoundLabel = vm.RoundLabel;

        if (_lastTenpaiCount == 0 && vm.TenpaiTiles.Count > 0)
        {
            _sound?.PlayVoice("tingpai");
        }

        _lastTenpaiCount = vm.TenpaiTiles.Count;

        _lastHandCount = hand;
        _lastDiscardTotal = discards;
        _lastMeldTotal = melds;
        _lastPhase = vm.Phase;
    }

    /// <summary>按钮点击 → 命令（与键盘快捷键同一条路径）。</summary>
    private void ActivateButton(ActionBar.Button b, TableViewModel vm)
    {
        if (b.Kind == ActionBar.Kind.DeclareCall)
        {
            RequestDeclareCall(vm);
            return;
        }

        if (!b.Enabled || _commands is null)
        {
            return;
        }

        switch (b.Kind)
        {
            case ActionBar.Kind.Kan:
                if (vm.Phase == "human_meld")
                {
                    _commands(GameCommand.KanMinkan());
                }
                else
                {
                    _commands(vm.HasAnkan ? GameCommand.KanAn() : GameCommand.KanKakan());
                }

                break;
            case ActionBar.Kind.Tsumo:
                RequestConfirm(L.T("app.ui.actionBar.win"), () => _commands(GameCommand.Tsumo()));
                break;
            case ActionBar.Kind.Ron:
                RequestConfirm(L.T("app.ui.actionBar.ron"), () => _commands(GameCommand.Ron()));
                break;
            case ActionBar.Kind.Pon:
                _commands(GameCommand.Pon());
                break;
            case ActionBar.Kind.Chi:
                _commands(GameCommand.Chi(b.Option));
                break;
            case ActionBar.Kind.Pass:
                _commands(GameCommand.Pass());
                break;
            case ActionBar.Kind.Flow:
                _commands(GameCommand.Flow());
                break;
        }
    }

    /// <summary>报听确认：第一次点只亮提示，3 秒内再点同一动作才提交。</summary>
    private void RequestDeclareCall(TableViewModel vm)
    {
        RequestConfirm(L.T("app.ui.actionBar.call"), () => BeginDeclareCall(vm));
    }

    /// <summary>危险动作二次确认；同一个动作在 3 秒内再点一次才执行。</summary>
    private void RequestConfirm(string label, Action action)
    {
        if (_confirmAction is not null)
        {
            if (string.Equals(_confirmLabel, label, StringComparison.Ordinal))
            {
                Action pending = _confirmAction;
                _confirmAction = null;
                _confirmLabel = string.Empty;
                pending();
                return;
            }

            _confirmAction = null;
        }

        _confirmAction = action;
        _confirmLabel = label;
        _confirmUntil = DateTime.UtcNow.AddSeconds(3);
    }

    /// <summary>
    /// 报听入口：出牌阶段先进入「待弃」态（下一张手牌打出即报听，再点一次取消）；
    /// 副露 / 荣和窗口立即宣言。不可报听时按钮不出现，这里也不发命令。
    /// </summary>
    private void BeginDeclareCall(TableViewModel vm)
    {
        if (_commands is null || vm.IsCalled || (vm.Actions & HumanAction.DeclareCall) == 0)
        {
            return;
        }

        if (vm.Phase == "human_discard")
        {
            _callArmed = !_callArmed;
            return;
        }

        _commands(GameCommand.DeclareCall());
    }

    public override bool OnKey(Keys key) => HandleKey(key, false);

    public override bool OnKey(Keys key, bool shift) => HandleKey(key, shift);

    private bool HandleKey(Keys key, bool shift)
    {
        if (_pauseMenu)
        {
            return HandlePauseKey(key);
        }

        if (key == Keys.F2)
        {
            if (_editor.Active)
            {
                _editor.Exit();
                LeaveEditorIfTemporary();
            }
            else
            {
                _editor.Enter();
            }

            return true;
        }

        if (_editor.Active)
        {
            bool handled = _editor.OnKey(key, shift);
            if (!_editor.Active)
            {
                LeaveEditorIfTemporary();
            }

            return handled;
        }

        if (key == Keys.Escape)
        {
            return HandleEscape();
        }

        if (key == Keys.M)
        {
            _pauseMenu = true;
            _pauseFocus = 0;
            return true;
        }

        var vm = _snapshot();

        // 局末 / 终局：面板外点击无效，这里只认键盘。
        if (vm.Phase == "match_over")
        {
            if (TryFlipWinner(key))
            {
                return true;
            }

            if (key is Keys.R or Keys.Enter)
            {
                _backToMenu?.Invoke();
                return true;
            }

            return false;
        }

        if (vm.Phase == "round_end")
        {
            if (TryFlipWinner(key))
            {
                return true;
            }

            if (key is Keys.Enter or Keys.Space or Keys.N)
            {
                _commands?.Invoke(GameCommand.NextRound());
                return true;
            }

            return false;
        }

        if (_commands is null)
        {
            return false;
        }

        switch (key)
        {
            case Keys.H:
                if ((vm.Actions & HumanAction.Tsumo) != 0)
                {
                    _commands(GameCommand.Tsumo());
                    return true;
                }

                // 按钮不可用时也把命令发给运行时：由它给出「不能和 / 赋不足 / 禁和」的原因，
                // 不能按了没反应。
                if (vm.Phase == "human_discard")
                {
                    _commands(GameCommand.Tsumo());
                    return true;
                }

                if ((vm.Actions & HumanAction.Ron) != 0)
                {
                    _commands(GameCommand.Ron());
                    return true;
                }

                return false;

            case Keys.P:
                if ((vm.Actions & HumanAction.Pon) != 0)
                {
                    _commands(GameCommand.Pon());
                    return true;
                }

                return false;

            case Keys.C:
                if ((vm.Actions & HumanAction.Chi) != 0)
                {
                    _commands(GameCommand.Chi(0));
                    return true;
                }

                return false;

            case Keys.K:
                if (vm.Phase == "human_meld" && (vm.Actions & HumanAction.Kan) != 0)
                {
                    _commands(GameCommand.KanMinkan());
                    return true;
                }

                if (vm.Phase == "human_discard" && (vm.Actions & HumanAction.Kan) != 0)
                {
                    _commands(vm.HasAnkan ? GameCommand.KanAn() : GameCommand.KanKakan());
                    return true;
                }

                return false;

            case Keys.Space:
                if ((vm.Actions & HumanAction.Pass) != 0)
                {
                    _commands(GameCommand.Pass());
                    return true;
                }

                return false;

            case Keys.F:
                if ((vm.Actions & HumanAction.Flow) != 0)
                {
                    _commands(GameCommand.Flow());
                    return true;
                }

                return false;

            case Keys.T:
                if ((vm.Actions & HumanAction.DeclareCall) != 0 || vm.IsCalled)
                {
                    BeginDeclareCall(vm);
                    return true;
                }

                return false;

            case Keys.N:
                if (vm.Phase == "round_end")
                {
                    _commands(GameCommand.NextRound());
                    return true;
                }

                return false;

            default:
                return false;
        }
    }

    /// <summary>多人和牌：← / → 翻页；只有一家或面板已关时返回 false（按键继续走后面的逻辑）。</summary>
    private bool TryFlipWinner(Keys key)
    {
        if (key is not (Keys.Left or Keys.Right) || _settlement is not { } settled || _settlementHidden)
        {
            return false;
        }

        return _overlay.Step(settled, key == Keys.Right ? 1 : -1);
    }

    /// <summary>
    /// ESC = 打开设置页，不退出对局、也不回菜单。
    /// 没有设置回调的演示/预览环境退回原来的返回逻辑。
    /// </summary>
    private bool HandleEscape()
    {
        var vm = _snapshot();
        bool settled = (vm.Phase is "round_end" or "match_over") && _settlement is not null;
        if (settled && !_settlementHidden)
        {
            _settlementHidden = true;
            return true;
        }

        _settlementHidden = false;
        _pauseMenu = true;
        _pauseFocus = 0;
        return true;
    }

    private bool HandlePauseKey(Keys key)
    {
        if (key is Keys.Escape or Keys.M)
        {
            _pauseMenu = false;
            return true;
        }

        if (key is Keys.Up or Keys.Down)
        {
            _pauseFocus = (_pauseFocus + (key == Keys.Up ? 2 : 1)) % 3;
            return true;
        }

        if (key is Keys.Enter or Keys.Space)
        {
            ActivatePause(_pauseFocus);
            return true;
        }

        return true;
    }

    private bool HandlePauseClick(float x, float y)
    {
        if (_pauseResume.Contains(x, y))
        {
            ActivatePause(0);
            return true;
        }

        if (_pauseSettings.Contains(x, y))
        {
            ActivatePause(1);
            return true;
        }

        if (_pauseMainMenu.Contains(x, y))
        {
            ActivatePause(2);
            return true;
        }

        return true;
    }

    private void ActivatePause(int index)
    {
        if (index == 2
            && MessageBox.Show(
                L.T("app.ui.table.pause.leaveBody"),
                L.T("app.ui.table.pause.leaveTitle"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        _pauseMenu = false;
        switch (index)
        {
            case 0:
                break;
            case 1:
                _openSettings?.Invoke();
                break;
            case 2:
                _backToMenu?.Invoke();
                break;
        }
    }

    private void DrawPauseMenu(ICanvas c)
    {
        float w = CanvasWidth;
        float h = CanvasHeight;
        float panelW = 196f;
        float panelH = 268f;
        float panelX = float.IsNaN(_pauseX) ? w - panelW - 18f : _pauseX;
        float panelY = float.IsNaN(_pauseY) ? Math.Max(72f, h * 0.20f) : _pauseY;
        panelX = Math.Clamp(panelX, 0, Math.Max(0, w - panelW));
        panelY = Math.Clamp(panelY, 0, Math.Max(0, h - panelH));
        var panel = new RectF(panelX, panelY, panelW, panelH);
        _pausePanel = panel;
        c.FillRoundRect(panel, 12, Color.Rgb(20, 34, 39).WithAlpha(242));
        c.StrokeRoundRect(panel, 12, Color.Rgb(132, 194, 222), 1.6f);
        c.DrawText(L.T("app.ui.table.pause.title"), new RectF(panel.X + 14, panel.Y + 8, panel.W - 28, 34),
            Color.Rgb(242, 230, 190), new TextStyle(21, Bold: true, Center: true));

        string[] labels = { L.T("app.ui.table.pause.resume"), L.T("app.ui.table.pause.settings"), L.T("app.ui.table.pause.mainMenu") };
        _pauseResume = new RectF(panel.X + 14, panel.Y + 52, panel.W - 28, 54);
        _pauseSettings = new RectF(panel.X + 14, panel.Y + 116, panel.W - 28, 54);
        _pauseMainMenu = new RectF(panel.X + 14, panel.Y + 180, panel.W - 28, 54);
        RectF[] rects = { _pauseResume, _pauseSettings, _pauseMainMenu };
        for (int i = 0; i < rects.Length; i++)
        {
            bool focused = i == _pauseFocus;
            c.FillRoundRect(rects[i], 9, focused ? Color.Rgb(56, 100, 122) : Color.Rgb(34, 56, 64));
            c.StrokeRoundRect(rects[i], 9, focused ? Color.Rgb(242, 201, 76) : Color.Rgb(132, 194, 222), focused ? 2.4f : 1.2f);
            c.DrawText(labels[i], rects[i], Color.Rgb(242, 230, 190), new TextStyle(18, Bold: true, Center: true));
        }
    }

    /// <summary>手牌命中：与绘制共用同一份矩形算式。</summary>
    private int HitTest(float x, float y)
    {
        var vm = _snapshot();
        if (vm.Seats.Count == 0)
        {
            return -1;
        }

        var self = vm.Seats[0];
        if ((vm.Actions & HumanAction.Discard) == 0 || self.Hand.Count == 0)
        {
            return -1;
        }

        var rects = TableSceneSkia.HandTileRects(_layout, self, 0);
        int count = Math.Min(rects.Count, self.Hand.Count);
        for (int i = 0; i < count; i++)
        {
            if (rects[i].Contains(x, y))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>菜单屏：完全由布局 JSON 驱动（菜单项 → action）。</summary>
public sealed class MenuScreen : Screen
{
    /// <summary>右下角作者署名（版本号由 <see cref="BuildInfo"/> 在构建时写入）。</summary>
    private const string Author = "公民北极星_Official·作";

    private readonly UiLayout _layout;
    private readonly Func<string, bool> _onAction;
    private readonly Action<string>? _openUrl;
    private readonly HashSet<string> _hover = new();
    private string _hoverLinkId = string.Empty;
    private int _hoverLinkIndex = -1;
    private readonly List<LayoutElement> _buttons = new();
    private int _focusButton = -1;
    private float _textScale = 1f;
    private string _playerName = string.Empty;
    private bool _resumeAvailable;

    public MenuScreen(UiLayout layout, Func<string, bool> onAction, Action<string>? openUrl = null,
        string? playerName = null) : base("menu")
    {
        _layout = layout;
        _onAction = onAction;
        _openUrl = openUrl;
        _playerName = playerName ?? string.Empty;

        foreach (var el in _layout.Elements)
        {
            if (el.Type == "button" && !string.IsNullOrEmpty(el.Action))
            {
                _buttons.Add(el);
            }
        }

        // 版本行：布局 JSON 只负责位置，文案在构建时由 git 生成。
        foreach (var el in _layout.Elements)
        {
            if (string.Equals(el.Id, "buildInfo", StringComparison.Ordinal))
            {
                el.Text = BuildInfo.Version + " · " + Author;
            }
        }
    }

    public override void Draw(ICanvas c, double time)
    {
        if (c is SkiaCanvas skia)
        {
            _textScale = skia.TextScale;
        }

        c.FillLinearGradient(new RectF(0, 0, Width, Height), 0,
            Color.Rgb(20, 28, 34), Color.Rgb(8, 12, 16));

        foreach (var el in _layout.Elements)
        {
            switch (el.Type)
            {
                case "rect":
                    c.FillRoundRect(el.Rect, el.Radius, ParseColor(el.Fill, Color.Rgb(30, 40, 46)));
                    if (!string.IsNullOrEmpty(el.Border))
                    {
                        c.StrokeRoundRect(el.Rect, el.Radius, ParseColor(el.Border, Color.White), 1.5f);
                    }

                    break;

                case "text":
                    DrawTextElement(c, el);
                    break;

                case "tile":
                    if (!string.IsNullOrEmpty(el.TileId))
                    {
                        c.DrawTile(el.TileId, el.Rect);
                    }

                    break;

                case "button":
                    bool disabled = string.Equals(el.Id, "btnResume", StringComparison.Ordinal) && !_resumeAvailable;
                    bool isHover = !disabled && _hover.Contains(el.Id);
                    var fill = disabled
                        ? Color.Rgb(24, 32, 36)
                        : isHover ? Color.Rgb(52, 86, 78) : ParseColor(el.Fill, Color.Rgb(34, 52, 56));
                    c.FillRoundRect(el.Rect, el.Radius <= 0 ? 10 : el.Radius, fill);
                    bool focused = _focusButton >= 0 && _focusButton < _buttons.Count && ReferenceEquals(_buttons[_focusButton], el);
                    c.StrokeRoundRect(el.Rect, el.Radius <= 0 ? 10 : el.Radius,
                        disabled ? Color.Rgb(62, 78, 74)
                            : focused ? Color.Rgb(242, 201, 76) : ParseColor(el.Border, Color.Rgb(196, 168, 96)),
                        focused && !disabled ? 2.5f : 1.5f);
                    string label = string.Equals(el.Id, "btnProfile", StringComparison.Ordinal)
                        ? L.T("app.ui.menu.profileButton", ("name", _playerName))
                        : UiText.Tr(el.Text ?? el.Id);
                    var style = FitButtonStyle(c, label, el.Rect, el.FontSize);
                    c.DrawText(label, el.Rect,
                        disabled ? Color.Rgb(105, 118, 112) : ParseColor(el.FontColor, Color.Rgb(240, 236, 220)), style);
                    break;
            }
        }

        if (_focusButton >= 0)
        {
            c.DrawText(L.T("app.ui.menu.navHint"), new RectF(0, Height - 34, Width, 22),
                Color.Rgb(159, 180, 170), new TextStyle(14, Center: true));
        }
    }

    private void SetPlayerName(string name) => _playerName = name ?? string.Empty;

    /// <summary>档案改名/切换后刷新菜单右上角的玩家按钮。</summary>
    public void RefreshPlayerName(string name) => SetPlayerName(name);

    /// <summary>没有可恢复存档时隐藏“继续上局”。</summary>
    public void SetResumeAvailable(bool available) => _resumeAvailable = available;

    private static TextStyle FitButtonStyle(ICanvas c, string text, RectF rect, float size)
    {
        float maxWidth = Math.Max(24, rect.W - 18);
        var style = new TextStyle(size, Bold: true, Center: true);
        while (size > 12 && c.MeasureText(text, style) > maxWidth)
        {
            size -= 1;
            style = style with { Size = size };
        }

        return style;
    }

    /// <summary>
    /// 普通文字直接整段绘制；带 <see cref="LayoutElement.Links"/> 的按片段横排，
    /// 悬停片段换成亮色（只变色不加粗，避免宽度跳动导致点击区错位）。
    /// </summary>
    private void DrawTextElement(ICanvas c, LayoutElement el)
    {
        string align = (el.Align ?? "center").Trim().ToLowerInvariant();

        if (el.Links is { Count: > 0 })
        {
            var color = ParseColor(el.FontColor, Color.White);
            var hover = Color.Rgb(242, 230, 190);
            var rects = LinkRects(el, _textScale);
            for (int i = 0; i < rects.Count; i++)
            {
                var (link, rect) = rects[i];
                bool lit = link.Url.Length > 0 && _hoverLinkId == el.Id && _hoverLinkIndex == i;
                c.DrawText(UiText.Tr(link.Text), rect, lit ? hover : color,
                    new TextStyle(el.FontSize, Center: false));
            }

            return;
        }

        c.DrawText(UiText.Tr(el.Text ?? string.Empty), el.Rect,
            ParseColor(el.FontColor, Color.White),
            new TextStyle(el.FontSize,
                Center: align != "left" && align != "right",
                Right: align == "right"));
    }

    /// <summary>署名片段各自的矩形（与绘制同一套测量，点击区=可见文字区）。</summary>
    public static IReadOnlyList<(LinkSegment Link, RectF Rect)> LinkRects(LayoutElement el, float textScale = 1f)
    {
        var result = new List<(LinkSegment, RectF)>();
        if (el.Links is not { Count: > 0 })
        {
            return result;
        }

        var style = new TextStyle(el.FontSize, Center: false);
        float scale = Math.Clamp(textScale, 0.8f, 1.5f);
        float total = 0f;
        foreach (var link in el.Links)
        {
            total += SkiaCanvas.Measure(UiText.Tr(link.Text), style) * scale;
        }

        string align = (el.Align ?? "center").Trim().ToLowerInvariant();
        float x = align == "left" ? el.Rect.X
            : align == "right" ? el.Rect.Right - total
            : el.Rect.CenterX - (total / 2f);

        foreach (var link in el.Links)
        {
            float w = SkiaCanvas.Measure(UiText.Tr(link.Text), style) * scale;
            result.Add((link, new RectF(x, el.Rect.Y, w, el.Rect.H)));
            x += w;
        }

        return result;
    }

    public override bool OnPointerMove(float x, float y)
    {
        _hover.Clear();
        _hoverLinkId = string.Empty;
        _hoverLinkIndex = -1;
        bool overLink = false;

        foreach (var el in _layout.Elements)
        {
            if (el.Links is { Count: > 0 } && el.Rect.Contains(x, y))
            {
                var rects = LinkRects(el, _textScale);
                for (int i = 0; i < rects.Count; i++)
                {
                    if (rects[i].Link.Url.Length > 0 && rects[i].Rect.Contains(x, y))
                    {
                        _hoverLinkId = el.Id;
                        _hoverLinkIndex = i;
                        overLink = true;
                    }
                }
            }

            if (el.Type == "button" && el.Rect.Contains(x, y))
            {
                _hover.Add(el.Id);
            }
        }

        return overLink || _hover.Count > 0;
    }

    public override bool OnClick(float x, float y)
    {
        foreach (var el in _layout.Elements)
        {
            // 署名链接优先于按钮：两者不重叠，顺序只是让 URL 片段先命中。
            if (el.Links is { Count: > 0 } && el.Rect.Contains(x, y))
            {
                foreach (var (link, rect) in LinkRects(el, _textScale))
                {
                    if (link.Url.Length > 0 && rect.Contains(x, y))
                    {
                        _openUrl?.Invoke(link.Url);
                        return true;
                    }
                }
            }

            if (el.Type == "button" && el.Rect.Contains(x, y) && !string.IsNullOrEmpty(el.Action))
            {
                if (string.Equals(el.Id, "btnResume", StringComparison.Ordinal) && !_resumeAvailable)
                {
                    return true;
                }

                return _onAction(el.Action!);
            }
        }

        return false;
    }

    public override bool OnKey(Keys key)
    {
        if (key is Keys.M or Keys.Escape)
        {
            return true;
        }

        if (key is Keys.Enter or Keys.Space)
        {
            if (_focusButton >= 0 && _focusButton < _buttons.Count)
            {
                return _onAction(_buttons[_focusButton].Action!);
            }
            return false;
        }

        int dx = key switch { Keys.Left => -1, Keys.Right => 1, _ => 0 };
        int dy = key switch { Keys.Up => -1, Keys.Down => 1, _ => 0 };
        if (dx != 0 || dy != 0)
        {
            MoveFocus(dx, dy);
            return true;
        }

        return false;
    }

    public override bool OnKey(Keys key, bool shift)
    {
        if (key == Keys.Tab && _buttons.Count > 0)
        {
            MoveFocus(shift ? -1 : 1, 0, cycle: true);
            return true;
        }
        return OnKey(key);
    }

    private void MoveFocus(int dx, int dy, bool cycle = false)
    {
        if (_buttons.Count == 0) return;
        if (_focusButton < 0)
        {
            _focusButton = 0;
            return;
        }

        var current = _buttons[_focusButton];
        LayoutElement? best = null;
        float bestScore = float.MaxValue;
        float rowTolerance = Math.Max(current.Rect.H, _buttons[0].Rect.H) * 0.7f;
        foreach (var candidate in _buttons)
        {
            if (ReferenceEquals(candidate, current)) continue;
            float cx = candidate.Rect.CenterX - current.Rect.CenterX;
            float cy = candidate.Rect.CenterY - current.Rect.CenterY;
            if (dy != 0 && MathF.Abs(cy) < rowTolerance) continue;
            if (dx != 0 && MathF.Abs(cy) > rowTolerance) continue;
            if (dy != 0 && MathF.Sign(cy) != dy) continue;
            if (dx != 0 && MathF.Sign(cx) != dx) continue;
            float score = MathF.Abs(dy != 0 ? cx : cy) + MathF.Abs(dy != 0 ? cy : cx) * 0.1f;
            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (best is not null)
        {
            _focusButton = _buttons.IndexOf(best);
        }
        else if (cycle)
        {
            _focusButton = (_focusButton + (dx >= 0 ? 1 : _buttons.Count - 1)) % _buttons.Count;
        }
    }

    private static Color ParseColor(string? hex, Color fallback)
    {
        if (string.IsNullOrEmpty(hex))
        {
            return fallback;
        }

        string s = hex.TrimStart('#');
        if (s.Length != 6 && s.Length != 8)
        {
            return fallback;
        }

        byte r = byte.Parse(s[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte g = byte.Parse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte b = byte.Parse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte a = s.Length == 8
            ? byte.Parse(s.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : (byte)255;
        return new Color(r, g, b, a);
    }
}
