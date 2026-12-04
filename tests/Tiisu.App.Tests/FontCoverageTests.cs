using System.IO;
using SkiaSharp;
using Xunit;

namespace Tiisu.App.Tests;

public sealed class FontCoverageTests
{
    [Theory]
    [InlineData("WenYuanRoundedSCVF.ttf")]
    [InlineData("LXGWNeoXiHeiPlus.ttf")]
    public void EmbeddedFont_CoversVersionAndUiText(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "fonts", fileName);
        Assert.True(File.Exists(path), "字体未复制到输出目录：" + path);

        using var typeface = SKTypeface.FromFile(path);
        Assert.NotNull(typeface);
        using var font = new SKFont(typeface);

        // 版本号里的代号（北斗）也必须在字体里，否则主菜单版本行会缺字。
        string required = "北斗" + BuildInfo.Version + "开源信息许可参考新手引导设置下一局和牌荣和报听战绩统计";
        foreach (char ch in required)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            Assert.True(font.ContainsGlyph(ch), "字体缺字：" + ch);
        }

        // GB18030-2022 级别 2 测试样本中出现的扩展区字符（公开回归样本）。
        foreach (int cp in new[] { 0x2B4E7, 0x2CD02, 0x29F7E, 0x2B127, 0x2B806 })
        {
            Assert.True(font.ContainsGlyph(cp), $"字体缺字：U+{cp:X}");
        }
    }
}
