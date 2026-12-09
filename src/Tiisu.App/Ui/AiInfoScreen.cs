using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;
using Tiisu.App.Rendering;
using Tiisu.App.Runtime;
using Tiisu.Engine.Ai;
using Tiisu.Localization;
using Color = Tiisu.App.Rendering.Color;

namespace Tiisu.App.Ui;

/// <summary>AI 信息：模型、权重、CPU 推理和公平性声明。</summary>
public sealed class AiInfoScreen : Screen
{
    private readonly Action _back;
    private RectF _backButton;

    public AiInfoScreen(Action back) : base("aiinfo")
    {
        _back = back;
    }

    public override void Draw(ICanvas c, double time)
    {
        c.FillLinearGradient(new RectF(0, 0, Width, Height), 0,
            Color.Rgb(18, 26, 30), Color.Rgb(8, 12, 16));
        c.DrawText(L.T("app.ui.aiInfo.title"), new RectF(0, 54, Width, 56),
            Color.Rgb(242, 230, 190), new TextStyle(42, Bold: true, Center: true));
        c.DrawText(L.T("app.ui.aiInfo.subtitle"), new RectF(0, 108, Width, 26),
            Color.Rgb(159, 180, 170), new TextStyle(16, Center: true));

        string? path = ModelWeightsStore.InstalledPath;
        string format = path is null ? "-" : Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        string sha = path is null || !File.Exists(path) ? "-" : ShortSha(path);
        string status = path is null
            ? L.T("app.ui.aiInfo.missing")
            : L.T("app.ui.aiInfo.available", ("format", format));

        var lines = new[]
        {
            (L.T("app.ui.aiInfo.model"), "7Neuu v4"),
            (L.T("app.ui.aiInfo.device"), "CPU"),
            (L.T("app.ui.aiInfo.status"), status),
            (L.T("app.ui.aiInfo.path"), DisplayPath(path)),
            (L.T("app.ui.aiInfo.sha"), sha),
            (L.T("app.ui.aiInfo.personas"), PersonaNames()),
            (L.T("app.ui.aiInfo.fairness"), L.T("app.ui.aiInfo.fairnessText")),
        };

        float y = 156;
        foreach (var (label, value) in lines)
        {
            var box = new RectF(150, y, Width - 300, 58);
            c.FillRoundRect(box, 12, Color.Rgb(26, 38, 34));
            c.StrokeRoundRect(box, 12, Color.Rgb(96, 122, 108), 1.2f);
            c.DrawText(label, new RectF(box.X + 20, box.Y + 8, 170, 42),
                Color.Rgb(242, 201, 76), new TextStyle(15, Bold: true, Center: false));
            c.DrawText(value, new RectF(box.X + 200, box.Y + 6, box.W - 220, 46),
                Color.Rgb(220, 228, 220), new TextStyle(14, Center: false));
            y += 66;
        }

        _backButton = new RectF(Width / 2f - 90, Height - 76, 180, 44);
        c.FillRoundRect(_backButton, 10, Color.Rgb(40, 58, 48));
        c.StrokeRoundRect(_backButton, 10, Color.Rgb(214, 178, 92), 1.5f);
        c.DrawText(L.T("app.ui.aiInfo.back"), _backButton, Color.Rgb(242, 230, 190),
            new TextStyle(17, Bold: true, Center: true));
    }

    private static string PersonaNames()
    {
        var names = new List<string>();
        foreach (AiPersona persona in AiPersonaCatalog.All)
        {
            names.Add(L.T(persona.NameKey));
        }

        return string.Join(" / ", names);
    }

    private static string DisplayPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "-";
        }

        string display = path!;
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (display.StartsWith(appData, StringComparison.OrdinalIgnoreCase))
        {
            display = "%APPDATA%" + display[appData.Length..];
        }

        // 路径太长会挤出信息框；保留头尾，中间省略。
        const int max = 52;
        if (display.Length > max)
        {
            int head = 24;
            int tail = max - head - 1;
            display = display[..head] + "…" + display[^tail..];
        }

        return display;
    }

    private static string ShortSha(string path)
    {
        try
        {
            byte[] hash = SHA256.HashData(File.ReadAllBytes(path));
            return Convert.ToHexString(hash)[..12];
        }
        catch
        {
            return "-";
        }
    }

    public override bool OnClick(float x, float y)
    {
        if (_backButton.Contains(x, y))
        {
            _back();
            return true;
        }

        return false;
    }

    public override bool OnPointerMove(float x, float y) => _backButton.Contains(x, y);

    public override bool OnKey(Keys key)
    {
        if (key is Keys.Escape or Keys.Enter or Keys.Space)
        {
            _back();
            return true;
        }

        return false;
    }
}
