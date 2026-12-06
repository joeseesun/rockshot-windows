/**
 * [INPUT]: 无
 * [OUTPUT]: CfHtml.Wrap（HTML 片段 → Windows 剪贴板 CF_HTML 文本，含字节偏移头）
 * [POS]: 剪贴板写 HTML 的格式层。Excel、WPS、飞书只认带 StartHTML/StartFragment 头的 CF_HTML，
 *        偏移按 UTF-8 字节计（WPF 写 HTML 格式时按 UTF-8 编码）。读回时不需要它。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;

namespace Rockshot.Core.Clips;

public static class CfHtml
{
    private const string HeaderTemplate = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
    private const string Prefix = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
    private const string Suffix = "<!--EndFragment--></body></html>";

    public static string Wrap(string fragment)
    {
        // 头部长度固定：四个偏移都是 10 位
        var headerLength = Encoding.UTF8.GetByteCount(string.Format(HeaderTemplate, 0, 0, 0, 0));
        var startHtml = headerLength;
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(Prefix);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(Suffix);
        return string.Format(HeaderTemplate, startHtml, endHtml, startFragment, endFragment) + Prefix + fragment + Suffix;
    }
}
