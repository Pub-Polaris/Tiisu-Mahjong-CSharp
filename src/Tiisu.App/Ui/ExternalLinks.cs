using System;
using System.Runtime.InteropServices;

namespace Tiisu.App.Ui;

/// <summary>
/// 外部链接打开：只允许 http/https/mailto，显式走 Win32 ShellExecuteW。
/// 失败时返回 false，不抛异常、不弹错误框。
/// </summary>
public static class ExternalLinks
{
    private const int SwShownormal = 1;
    private const int ShellExecuteSuccess = 32;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr ShellExecuteW(
        IntPtr hwnd,
        string? lpOperation,
        string lpFile,
        string? lpParameters,
        string? lpDirectory,
        int nShowCmd);

    public static bool IsAllowed(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(parsed.Scheme, Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool TryOpen(string? url)
    {
        if (!IsAllowed(url, out Uri uri))
        {
            return false;
        }

        try
        {
            IntPtr result = ShellExecuteW(IntPtr.Zero, "open", uri.AbsoluteUri, null, null, SwShownormal);
            return result.ToInt64() > ShellExecuteSuccess;
        }
        catch
        {
            return false;
        }
    }
}
