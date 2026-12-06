/**
 * [INPUT]: 依赖 Privacy/SensitiveDataDetector、Ocr/OcrLayout（OcrLine.BoxOfRange、OcrBox）
 * [OUTPUT]: RedactionTarget、RedactionRegion、SensitiveRegions.FromText、SensitiveRegions.FromFaces、SensitiveRegions.Merge
 * [POS]: 自动打码的几何层，移植自 macOS 版 AnnotateSensitiveRedactionService。
 *        把字符区间换成像素框、加边距、裁到图内、合并重叠；人脸框向上多扩以盖住发际线。
 *        App 层拿到结果后，一次性生成 Blur 标注，作为一步撤销。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Ocr;

namespace Rockshot.Core.Privacy;

[Flags]
public enum RedactionTarget { None = 0, Text = 1, Faces = 2, All = Text | Faces }

public sealed record RedactionRegion(OcrBox Box, string Reason);

public static class SensitiveRegions
{
    /// <summary>文字框四周的边距，按行高的倍数。</summary>
    private const double TextPadInHeights = 0.18;

    public static List<RedactionRegion> FromText(IEnumerable<OcrLine> lines, double imageWidth, double imageHeight)
    {
        var regions = new List<RedactionRegion>();
        foreach (var line in lines)
        {
            foreach (var match in SensitiveDataDetector.Detect(line.Text))
            {
                var box = line.BoxOfRange(match.Start, match.Length);
                if (box.IsEmpty) continue;
                var pad = box.Height * TextPadInHeights;
                var padded = box.Inflate(pad, pad).Clamp(imageWidth, imageHeight);
                if (!padded.IsEmpty) regions.Add(new RedactionRegion(padded, match.Kind.ToString()));
            }
        }
        return Merge(regions);
    }

    /// <summary>人脸检测框只到眉毛到下巴，左右各扩 20%、上扩 45%、下扩 15%，盖住头发与轮廓。</summary>
    public static List<RedactionRegion> FromFaces(IEnumerable<OcrBox> faces, double imageWidth, double imageHeight) =>
        Merge(faces.Select(f => new OcrBox(f.X - f.Width * 0.2, f.Y - f.Height * 0.45, f.Width * 1.4, f.Height * 1.6).Clamp(imageWidth, imageHeight))
            .Where(b => !b.IsEmpty)
            .Select(b => new RedactionRegion(b, "Face"))
            .ToList());

    /// <summary>反复合并相交的框，直到没有相交。原因取第一个。</summary>
    public static List<RedactionRegion> Merge(List<RedactionRegion> regions)
    {
        var result = new List<RedactionRegion>(regions);
        bool merged;
        do
        {
            merged = false;
            for (var i = 0; i < result.Count && !merged; i++)
                for (var j = i + 1; j < result.Count; j++)
                {
                    if (!result[i].Box.Intersects(result[j].Box)) continue;
                    result[i] = result[i] with { Box = OcrBox.Union([result[i].Box, result[j].Box]) };
                    result.RemoveAt(j);
                    merged = true;
                    break;
                }
        } while (merged);
        return result;
    }
}
