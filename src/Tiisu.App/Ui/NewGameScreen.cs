using System;
using System.Windows.Forms;
using Tiisu.App.Rendering;
using Tiisu.App.Runtime;
using Tiisu.Localization;
using Color = Tiisu.App.Rendering.Color;

namespace Tiisu.App.Ui;

/// <summary>新游戏：先选存档位，再选场次。</summary>
public sealed class NewGameScreen : Screen
{
    private readonly Action<int, int> _start;
    private readonly Action _back;
    private readonly Func<int, SaveState?> _load;
    private readonly int[] _modes = { 1, 4, 8, 16 };
    private int _slot = 1;
    private RectF _backButton;
    private readonly RectF[] _slots = new RectF[3];
    private readonly RectF[] _modeButtons = new RectF[4];

    public NewGameScreen(Func<int, SaveState?> load, Action<int, int> start, Action back) : base("newgame")
    {
        _load = load;
        _start = start;
        _back = back;
    }

    public override void Draw(ICanvas c, double time)
    {
        c.FillLinearGradient(new RectF(0, 0, Width, Height), 0, Color.Rgb(18, 26, 30), Color.Rgb(8, 12, 16));
        c.DrawText(L.T("app.ui.newGame.title"), new RectF(0, 48, Width, 54),
            Color.Rgb(242, 230, 190), new TextStyle(40, Bold: true, Center: true));
        c.DrawText(L.T("app.ui.newGame.slotLabel"), new RectF(150, 118, Width - 300, 24),
            Color.Rgb(159, 180, 170), new TextStyle(16));

        float slotGroup = 3 * 250 + 2 * 30;
        float slotX = (Width - slotGroup) / 2f;
        for (int i = 0; i < 3; i++)
        {
            _slots[i] = new RectF(slotX + i * 280, 160, 250, 68);
            bool selected = _slot == i + 1;
            c.FillRoundRect(_slots[i], 10, selected ? Color.Rgb(52, 86, 78) : Color.Rgb(26, 38, 34));
            c.StrokeRoundRect(_slots[i], 10, selected ? Color.Rgb(242, 201, 76) : Color.Rgb(96, 122, 108), 1.5f);
            c.DrawText(L.T("app.ui.newGame.slot", ("slot", i + 1)),
                new RectF(_slots[i].X, _slots[i].Y + 6, _slots[i].W, 26),
                Color.Rgb(240, 236, 220), new TextStyle(18, Bold: true, Center: true));
            SaveState? save = _load(i + 1);
            string detail = save is null
                ? L.T("app.ui.loadGame.empty")
                : L.T("app.ui.loadGame.detail", ("mode", ModeText(save.ModeTarget)), ("hand", save.HandNumber));
            c.DrawText(detail, new RectF(_slots[i].X + 6, _slots[i].Y + 36, _slots[i].W - 12, 22),
                Color.Rgb(159, 180, 170), new TextStyle(13, Center: true));
        }

        c.DrawText(L.T("app.ui.newGame.modeLabel"), new RectF(150, 262, Width - 300, 24),
            Color.Rgb(159, 180, 170), new TextStyle(16, Center: true));
        float modeGroup = 2 * 300 + 40;
        float modeX = (Width - modeGroup) / 2f;
        for (int i = 0; i < 4; i++)
        {
            _modeButtons[i] = new RectF(modeX + (i % 2) * 340, 296 + (i / 2) * 100, 300, 78);
            c.FillRoundRect(_modeButtons[i], 14, Color.Rgb(33, 51, 58));
            c.StrokeRoundRect(_modeButtons[i], 14, Color.Rgb(185, 155, 85), 1.5f);
            c.DrawText(ModeText(_modes[i]), _modeButtons[i], Color.Rgb(242, 230, 190),
                new TextStyle(24, Bold: true, Center: true));
        }

        _backButton = new RectF(Width / 2f - 90, Height - 76, 180, 44);
        c.FillRoundRect(_backButton, 10, Color.Rgb(40, 58, 48));
        c.StrokeRoundRect(_backButton, 10, Color.Rgb(214, 178, 92), 1.5f);
        c.DrawText(L.T("app.ui.newGame.back"), _backButton, Color.Rgb(242, 230, 190),
            new TextStyle(17, Bold: true, Center: true));
    }

    private static string ModeText(int mode) => mode switch
    {
        1 => L.T("app.ui.menu.mode1"),
        4 => L.T("app.ui.menu.mode4"),
        8 => L.T("app.ui.menu.mode8"),
        _ => L.T("app.ui.menu.mode16"),
    };

    public override bool OnClick(float x, float y)
    {
        if (_backButton.Contains(x, y))
        {
            _back();
            return true;
        }

        for (int i = 0; i < 3; i++)
        {
            if (_slots[i].Contains(x, y))
            {
                _slot = i + 1;
                return true;
            }
        }

        for (int i = 0; i < 4; i++)
        {
            if (_modeButtons[i].Contains(x, y))
            {
                _start(_modes[i], _slot);
                return true;
            }
        }

        return false;
    }

    public override bool OnPointerMove(float x, float y) =>
        _backButton.Contains(x, y) || Array.Exists(_slots, r => r.Contains(x, y))
        || Array.Exists(_modeButtons, r => r.Contains(x, y));

    public override bool OnKey(Keys key)
    {
        if (key is Keys.Escape)
        {
            _back();
            return true;
        }

        return false;
    }
}
