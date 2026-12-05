using System;
using System.Collections.Generic;
using System.Linq;
using Tiisu.App.Rendering;
using Tiisu.App.Ui.Markdown;
using Color = Tiisu.App.Rendering.Color;

namespace Tiisu.App.Ui;

/// <summary>
/// 可复用的 Markdown 文本面板：按给定矩形宽度自动换行，支持标题 / 列表 / 引用 /
/// 代码 / 表格 / 链接 / 分页。自己不负责卡片背景与按钮，只负责矩形内的内容。
/// </summary>
public sealed class MarkdownView
{
    public sealed record LinkHit(RectF Bounds, string Url);

    private sealed record Run(string Text, string? Url, bool Code);

    private sealed record Line(
        string Text,
        TextStyle Style,
        float Indent,
        float Height,
        Color Color,
        IReadOnlyList<Run>? Runs = null,
        bool Rule = false,
        IReadOnlyList<string>? Cells = null,
        float[]? Widths = null);

    private readonly List<Line> _lines = new();

    public float ContentWidth { get; private set; }

    public int LineCount => _lines.Count;

    public void Build(string? text, float contentWidth, bool markdown = true)
    {
        ContentWidth = Math.Max(1f, contentWidth);
        _lines.Clear();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!markdown)
        {
            BuildPlain(text);
            return;
        }

        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocument.Parse(text);
        var heading = Color.Rgb(242, 201, 76);
        var body = Color.Rgb(216, 224, 214);
        var muted = Color.Rgb(159, 180, 170);

        for (int i = 0; i < blocks.Count; i++)
        {
            MarkdownBlock block = blocks[i];
            switch (block.Kind)
            {
                case MarkdownBlockKind.Heading:
                    float size = block.Level switch { 1 => 24f, 2 => 20f, 3 => 17f, _ => 15f };
                    AddRuns(RunsOf(block), new TextStyle(size, Bold: true, Center: false), 0f, 30f, heading);
                    AddBlank(6);
                    break;

                case MarkdownBlockKind.Paragraph:
                    AddRuns(RunsOf(block), new TextStyle(13, Center: false), 0f, 20f, body);
                    AddBlank(6);
                    break;

                case MarkdownBlockKind.Bullet:
                    AddRuns(
                        new[] { new Run("· ", null, false) }.Concat(RunsOf(block)).ToArray(),
                        new TextStyle(13, Center: false), 14f, 20f, body);
                    AddBlank(3);
                    break;

                case MarkdownBlockKind.Quote:
                    AddRuns(
                        new[] { new Run("│ ", null, false) }.Concat(RunsOf(block)).ToArray(),
                        new TextStyle(13, Center: false), 14f, 20f, muted);
                    AddBlank(4);
                    break;

                case MarkdownBlockKind.Code:
                    foreach (string raw in block.Text.Split('\n'))
                    {
                        AddRuns(new[] { new Run(raw.Length == 0 ? " " : raw, null, true) },
                            new TextStyle(12, Center: false), 14f, 17f, Color.Rgb(196, 232, 190));
                    }

                    AddBlank(6);
                    break;

                case MarkdownBlockKind.Table:
                {
                    var rows = new List<MarkdownBlock>();
                    while (i < blocks.Count && blocks[i].Kind == MarkdownBlockKind.Table)
                    {
                        rows.Add(blocks[i]);
                        i++;
                    }

                    i--;
                    if (rows.Count == 0 || rows[0].Cells is not { Count: > 0 })
                    {
                        break;
                    }

                    float[] widths = TableWidths(rows.Select(r => r.Cells!));
                    foreach (MarkdownBlock row in rows)
                    {
                        Add(new Line(string.Empty, new TextStyle(12, Bold: row.Header, Center: false),
                            0f, 22f, row.Header ? heading : body, Cells: row.Cells, Widths: widths));
                        if (row.Header)
                        {
                            Add(new Line(string.Empty, new TextStyle(12), 0f, 1f, muted, Rule: true));
                        }
                    }

                    AddBlank(4);
                    break;
                }

                case MarkdownBlockKind.Rule:
                    Add(new Line(string.Empty, new TextStyle(12), 0f, 1f, muted, Rule: true));
                    AddBlank(6);
                    break;
            }
        }
    }

    private void BuildPlain(string text)
    {
        var body = Color.Rgb(216, 224, 214);
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (raw.Length == 0)
            {
                AddBlank(6);
                continue;
            }

            AddRuns(new[] { new Run(raw, null, false) },
                new TextStyle(12, Center: false), 0f, 18f, body);
            AddBlank(2);
        }
    }

    private static IReadOnlyList<Run> RunsOf(MarkdownBlock block)
    {
        if (block.Inlines is not { Count: > 0 })
        {
            return new[] { new Run(block.Text, null, false) };
        }

        var runs = new List<Run>();
        foreach (MarkdownInline inline in block.Inlines)
        {
            if (inline.Text.Length == 0)
            {
                continue;
            }

            runs.Add(new Run(inline.Text,
                inline.Kind == MarkdownInlineKind.Link ? inline.Url : null,
                inline.Kind == MarkdownInlineKind.Code));
        }

        return runs.Count == 0 ? new[] { new Run(block.Text, null, false) } : runs;
    }

    private void AddRuns(IReadOnlyList<Run> runs, TextStyle style, float indent, float lineHeight, Color color)
    {
        float maxWidth = Math.Max(1f, ContentWidth - indent);
        var current = new List<Run>();
        float width = 0f;

        foreach (Run run in runs)
        {
            foreach (char ch in run.Text)
            {
                string glyph = ch.ToString();
                float glyphWidth = SkiaCanvas.Measure(glyph, style);
                if (current.Count > 0 && width + glyphWidth > maxWidth)
                {
                    Flush();
                }

                if (current.Count > 0
                    && current[^1].Url == run.Url
                    && current[^1].Code == run.Code)
                {
                    current[^1] = current[^1] with { Text = current[^1].Text + glyph };
                }
                else
                {
                    current.Add(new Run(glyph, run.Url, run.Code));
                }

                width += glyphWidth;
            }
        }

        if (current.Count > 0)
        {
            Flush();
        }

        void Flush()
        {
            string text = string.Concat(current.Select(r => r.Text));
            Add(new Line(text, style, indent, lineHeight, color, Runs: current.ToArray()));
            current.Clear();
            width = 0f;
        }
    }

    public IReadOnlyList<(int Start, int Count)> Paginate(float pageHeight)
    {
        var pages = new List<(int Start, int Count)>();
        if (_lines.Count == 0)
        {
            pages.Add((0, 0));
            return pages;
        }

        int start = 0;
        float y = 0f;
        for (int i = 0; i < _lines.Count; i++)
        {
            float h = _lines[i].Height + 4f;
            if (y > 0 && y + h > pageHeight)
            {
                pages.Add((start, i - start));
                start = i;
                y = 0f;
            }

            y += h;
        }

        pages.Add((start, _lines.Count - start));
        return pages;
    }

    public void Draw(ICanvas c, RectF card, int start, int count, float offsetY, ICollection<LinkHit>? links)
    {
        float y = card.Y + 8f + offsetY;
        int end = Math.Min(_lines.Count, start + count);
        for (int i = Math.Max(0, start); i < end; i++)
        {
            Line line = _lines[i];
            if (line.Rule)
            {
                c.FillRect(new RectF(card.X + 16, y, card.W - 32, 1), line.Color.WithAlpha(150));
            }
            else if (line.Cells is { Count: > 0 } cells && line.Widths is { Length: > 0 } widths)
            {
                float x = card.X + 14 + line.Indent;
                for (int col = 0; col < cells.Count && col < widths.Length; col++)
                {
                    c.DrawText(cells[col], new RectF(x, y, Math.Max(1, widths[col] - 10), line.Height),
                        line.Color, line.Style);
                    x += widths[col];
                }
            }
            else if (line.Runs is { Count: > 0 } runs)
            {
                float x = card.X + 14 + line.Indent;
                foreach (Run run in runs)
                {
                    string text = run.Text;
                    if (text.Length == 0)
                    {
                        continue;
                    }

                    TextStyle style = run.Code ? line.Style with { Size = line.Style.Size - 1f } : line.Style;
                    float width = c.MeasureText(text, style);
                    Color color = run.Url is null ? line.Color : Color.Rgb(242, 201, 76);
                    c.DrawText(text, new RectF(x, y, width, line.Height), color, style);
                    if (run.Url is not null)
                    {
                        c.FillRect(new RectF(x, y + line.Height - 3f, width, 1f),
                            Color.Rgb(242, 201, 76).WithAlpha(150));
                        links?.Add(new LinkHit(new RectF(x, y, width, line.Height), run.Url));
                    }

                    x += width;
                }
            }
            else
            {
                c.DrawText(line.Text,
                    new RectF(card.X + 14 + line.Indent, y, card.W - 28 - line.Indent, line.Height),
                    line.Color, line.Style);
            }

            y += line.Height + 4f;
        }
    }

    private float[] TableWidths(IEnumerable<IReadOnlyList<string>> rows)
    {
        var all = rows.ToList();
        int columns = all.Count == 0 ? 0 : all.Max(r => r.Count);
        if (columns == 0)
        {
            return Array.Empty<float>();
        }

        var style = new TextStyle(12, Center: false);
        var widths = new float[columns];
        foreach (IReadOnlyList<string> row in all)
        {
            for (int c = 0; c < row.Count; c++)
            {
                widths[c] = Math.Max(widths[c], SkiaCanvas.Measure(row[c], style) + 20);
            }
        }

        float total = widths.Sum();
        float available = Math.Max(1f, ContentWidth - 28f);
        if (total > available)
        {
            float scale = available / total;
            for (int i = 0; i < widths.Length; i++)
            {
                widths[i] = Math.Max(40, widths[i] * scale);
            }
        }

        return widths;
    }

    private void Add(Line line) => _lines.Add(line);

    private void AddBlank(float height) =>
        _lines.Add(new Line(string.Empty, new TextStyle(8), 0f, height, Color.Transparent));
}
