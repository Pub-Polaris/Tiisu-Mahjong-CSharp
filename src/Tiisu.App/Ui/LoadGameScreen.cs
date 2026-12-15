using System;
using System.Windows.Forms;
using Tiisu.App.Rendering;
using Tiisu.App.Runtime;
using Tiisu.Localization;
using Color = Tiisu.App.Rendering.Color;

namespace Tiisu.App.Ui;

/// <summary>继续：列出三个存档位。</summary>
public sealed class LoadGameScreen : Screen
{
    private readonly Func<int, SaveState?> _load;
    private readonly Action<int> _resume;
    private readonly Action _back;
    private RectF _backButton;
    private readonly RectF[] _rows = new RectF[3];

    public LoadGameScreen(Func<int, SaveState?> load, Action<int> resume, Action back) : base("loadgame")
    {
        _load = load;
        _resume = resume;
        _back = back;
    }

    private static string ModeText(int mode) => mode switch
    {
        1 => L.T("app.ui.menu.mode1"),
        4 => L.T("app.ui.menu.mode4"),
        8 => L.T("app.ui.menu.mode8"),
        _ => L.T("app.ui.menu.mode16"),
    };

    public override void Draw(ICanvas c, double time)
    {
        c.FillLinearGradient(new RectF(0, 0, Width, Height), 0, Color.Rgb(18, 26, 30), Color.Rgb(8, 12, 16));
        c.DrawText(L.T("app.ui.loadGame.title"), new RectF(0, 54, Width, 54),
            Color.Rgb(242, 230, 190), new TextStyle(40, Bold: true, Center: true));
        c.DrawText(L.T("app.ui.loadGame.subtitle"), new RectF(0, 108, Width, 24),
            Color.Rgb(159, 180, 170), new TextStyle(16, Center: true));

        for (int i = 0; i < 3; i++)
        {
            SaveState? save = _load(i + 1);
            _rows[i] = new RectF(170, 166 + i * 116, Width - 340, 92);
            c.FillRoundRect(_rows[i], 14, Color.Rgb(26, 38, 34));
            c.StrokeRoundRect(_rows[i], 14, Color.Rgb(96, 122, 108), 1.2f);
            c.DrawText(L.T("app.ui.loadGame.slot", ("slot", i + 1)),
                new RectF(_rows[i].X + 20, _rows[i].Y + 10, 120, 28),
                Color.Rgb(242, 201, 76), new TextStyle(18, Bold: true));
            string detail = save is null
                ? L.T("app.ui.loadGame.empty")
                : L.T("app.ui.loadGame.detail", ("mode", ModeText(save.ModeTarget)), ("hand", save.HandNumber));
            c.DrawText(detail, new RectF(_rows[i].X + 150, _rows[i].Y + 20, _rows[i].W - 170, 46),
                Color.Rgb(220, 228, 220), new TextStyle(17));
        }

        _backButton = new RectF(Width / 2f - 90, Height - 76, 180, 44);
        c.FillRoundRect(_backButton, 10, Color.Rgb(40, 58, 48));
        c.StrokeRoundRect(_backButton, 10, Color.Rgb(214, 178, 92), 1.5f);
        c.DrawText(L.T("app.ui.newGame.back"), _backButton, Color.Rgb(242, 230, 190),
            new TextStyle(17, Bold: true, Center: true));
    }

    public override bool OnClick(float x, float y)
    {
        if (_backButton.Contains(x, y))
        {
            _back();
            return true;
        }

        for (int i = 0; i < 3; i++)
        {
            if (_rows[i].Contains(x, y))
            {
                if (_load(i + 1) is not null)
                {
                    _resume(i + 1);
                }

                return true;
            }
        }

        return false;
    }

    public override bool OnPointerMove(float x, float y) =>
        _backButton.Contains(x, y) || Array.Exists(_rows, r => r.Contains(x, y));

    public override bool OnKey(Keys key)
    {
        if (key == Keys.Escape)
        {
            _back();
            return true;
        }

        return false;
    }
}
