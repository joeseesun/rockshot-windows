/**
 * [INPUT]: 无外部依赖
 * [OUTPUT]: MockupPreset（八个 3D 倾斜预设）
 * [POS]: Mockup 的预设表，数值照抄 macOS 版 AnnotateMockupPreset：绕 X/Y/Z 旋转的角度、透视强度（越小越强）、留白。
 *        App 层 MockupWindow 用 WPF Viewport3D 按这些参数渲染。Key 用作界面文案键的后缀。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Composer;

public sealed record MockupPreset(string Key, double RotationX, double RotationY, double RotationZ, double Perspective, double Padding)
{
    public static readonly IReadOnlyList<MockupPreset> All =
    [
        new("flat", 0, 0, 0, 0.5, 40),
        new("leftTilt", 0, -15, 0, 0.5, 60),
        new("rightTilt", 0, 15, 0, 0.5, 60),
        new("topView", 15, 0, 0, 0.4, 60),
        new("isometricLeft", 12, -20, 0, 0.3, 80),
        new("isometricRight", 12, 20, 0, 0.3, 80),
        new("heroShot", 8, -25, 2, 0.25, 100),
        new("dramatic", 20, -30, 5, 0.2, 120),
    ];

    /// <summary>
    /// 透视强度换成相机视角（度）：perspective 越小越「广角」。0.5 约 20°，0.2 约 50°。
    /// 相机距离按视角反推，保证平放时画面正好铺满。
    /// </summary>
    public double FieldOfView => Math.Clamp(10 / Math.Max(Perspective, 0.05), 12, 60);
}
