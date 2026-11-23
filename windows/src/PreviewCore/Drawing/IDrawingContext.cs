namespace PreviewCore.Drawing;

/// <summary>
/// Drawing abstraction used by <see cref="MarkupRenderer"/> so the same markup code renders on screen (Direct2D,
/// app layer) and into bitmaps for saving (<see cref="SoftwareCanvas"/>, or Direct2D off-screen in the app).
/// User space is image pixels with the origin at the bottom-left, like the Core Graphics contexts on macOS.
/// </summary>
public interface IDrawingContext
{
    void SaveState();
    void RestoreState();

    /// <summary>Prepends <paramref name="transform"/> to the current transform (CGContextConcatCTM).</summary>
    void ConcatTransform(AffineTransform transform);

    /// <summary>Intersects the clip with the path (anti-aliased).</summary>
    void ClipToPath(GraphicsPath path, FillRule rule = FillRule.NonZero);

    void FillPath(GraphicsPath path, RGBAColor color, FillRule rule = FillRule.NonZero);

    void StrokePath(GraphicsPath path, RGBAColor color, double lineWidth, LineCap cap = LineCap.Round, LineJoin join = LineJoin.Round);

    /// <summary>Draws the image scaled into <paramref name="destination"/> (top image row at the rectangle's max Y).</summary>
    void DrawImage(RGBABuffer image, RectD destination);

    /// <summary>Lays out wrapped text inside <paramref name="frame"/>, first line at the top (CTFramesetter).</summary>
    void DrawText(string text, RectD frame, string fontName, double fontSize, RGBAColor color);
}

/// <summary>Optional text drawing for <see cref="SoftwareCanvas"/> (DirectWrite in the app). Without one, text is skipped.</summary>
public interface ITextRasterizer
{
    /// <summary>Draws text into <paramref name="canvas"/>; <paramref name="frame"/> is in the canvas's current user space.</summary>
    void DrawText(SoftwareCanvas canvas, string text, RectD frame, string fontName, double fontSize, RGBAColor color);
}
