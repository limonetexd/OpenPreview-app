using PreviewCore;

namespace OpenPreview.Pdf.Tests;

public class AnnotationTests
{
    private static readonly RGBAColor Underlined = new(236 / 255.0, 40 / 255.0, 20 / 255.0);

    private static List<PdfAnnotation> Samples() =>
    [
        new() { Type = PdfAnnotationType.Highlight, Bounds = new RectD(72, 580, 200, 16), Color = new RGBAColor(1, 0.9, 0.2), Contents = "quick" },
        new() { Type = PdfAnnotationType.Underline, Bounds = new RectD(72, 560, 200, 16), Color = Underlined },
        new() { Type = PdfAnnotationType.StrikeOut, Bounds = new RectD(72, 540, 200, 16), Color = Underlined },
        new() { Type = PdfAnnotationType.Square, Bounds = new RectD(100, 100, 120, 60), Color = new RGBAColor(1, 0, 0), InteriorColor = new RGBAColor(0, 0, 1), BorderWidth = 3 },
        new() { Type = PdfAnnotationType.Circle, Bounds = new RectD(250, 100, 80, 80), Color = new RGBAColor(0, 0.5, 0), BorderWidth = 2 },
        new()
        {
            Type = PdfAnnotationType.Line, LineStart = new PointD(100, 300), LineEnd = new PointD(200, 350), EndStyle = PdfLineEnding.ClosedArrow,
            Color = new RGBAColor(1, 0, 0), InteriorColor = new RGBAColor(1, 0, 0), BorderWidth = 2,
        },
        new() { Type = PdfAnnotationType.Ink, Strokes = [[new PointD(300, 300), new PointD(320, 330), new PointD(340, 300)]], Color = RGBAColor.Black, BorderWidth = 1.5 },
        new()
        {
            Type = PdfAnnotationType.FreeText, Bounds = new RectD(350, 200, 150, 40), Contents = "Text", FontName = "Helv", FontSize = 14,
            FontColor = new RGBAColor(0, 0, 1), Alignment = PdfTextAlignment.Center, BorderWidth = 0,
        },
        new() { Type = PdfAnnotationType.Text, Bounds = new RectD(400, 400, 20, 20), Color = new RGBAColor(1, 0.85, 0), Icon = "Note", Contents = "A note" },
        PdfTools.MakeRedaction(new RectD(500, 500, 50, 20)),
    ];

    private static void AssertClose(double expected, double actual) => Assert.InRange(actual, expected - 0.01, expected + 0.01);

    private static void AssertClose(RectD expected, RectD actual)
    {
        AssertClose(expected.X, actual.X);
        AssertClose(expected.Y, actual.Y);
        AssertClose(expected.Width, actual.Width);
        AssertClose(expected.Height, actual.Height);
    }

    private static void AssertClose(RGBAColor? expected, RGBAColor? actual)
    {
        Assert.Equal(expected is null, actual is null);
        if (expected is not { } e || actual is not { } a) return;
        AssertClose(e.R, a.R);
        AssertClose(e.G, a.G);
        AssertClose(e.B, a.B);
    }

    [Fact]
    public void RoundTripKeepsEveryKind()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        foreach (var a in Samples()) doc.AddAnnotation(0, a);
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        var back = saved.GetAnnotations(0);
        Assert.Equal(Samples().Select(a => a.Type), back.Select(a => a.Type));

        foreach (var (want, got) in Samples().Zip(back))
        {
            AssertClose(want.Color, got.Color);
            Assert.Equal(want.Contents, got.Contents);
            Assert.Null(got.Author);
            Assert.NotNull(got.Modified);
            if (want.IsTextMarkup)
            {
                var quad = Assert.Single(got.Quads);
                AssertClose(want.Bounds, quad.Bounds);
            }
            else if (want.Type is PdfAnnotationType.Square or PdfAnnotationType.Circle or PdfAnnotationType.FreeText
                     or PdfAnnotationType.Text or PdfAnnotationType.Redact)
            {
                AssertClose(want.Bounds, got.Bounds);
            }
        }

        var square = back[3];
        AssertClose(want: new RGBAColor(0, 0, 1), got: square.InteriorColor);
        Assert.Equal(3, square.BorderWidth);

        var line = back[5];
        AssertClose(100, line.LineStart.X);
        AssertClose(350, line.LineEnd.Y);
        Assert.Equal(PdfLineEnding.ClosedArrow, line.EndStyle);
        Assert.True(line.Bounds.Contains(new PointD(150, 325)));

        var ink = back[6];
        var stroke = Assert.Single(ink.Strokes);
        Assert.Equal(3, stroke.Count);
        AssertClose(330, stroke[1].Y);

        var text = back[7];
        Assert.Equal("Helv", text.FontName);
        AssertClose(14, text.FontSize);
        AssertClose(new RGBAColor(0, 0, 1), text.FontColor);
        Assert.Equal(PdfTextAlignment.Center, text.Alignment);
        Assert.Equal(0, text.BorderWidth);

        Assert.Equal("Note", back[8].Icon);
        Assert.True(back[9].IsRedaction);
    }

    private static void AssertClose(RGBAColor want, RGBAColor? got) => AssertClose((RGBAColor?)want, got);

    [Fact]
    public void AuthorIsOnlyWrittenWhenGiven()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var note = new PdfAnnotation { Type = PdfAnnotationType.Text, Bounds = new RectD(10, 10, 20, 20), Color = RGBAColor.Yellow };
        doc.AddAnnotation(0, note);
        doc.AddAnnotation(0, note with { Bounds = new RectD(50, 10, 20, 20), Author = "Tester" });
        var bytes = doc.SaveToBytes();
        using var saved = PdfDocument.Load(bytes);
        Assert.Equal([null, "Tester"], saved.GetAnnotations(0).Select(a => a.Author));
        var user = Environment.UserName;
        if (user.Length >= 4) Assert.DoesNotContain(user, TestPdf.Inflated(bytes), StringComparison.OrdinalIgnoreCase);

        var second = saved.GetAnnotations(0)[1];
        Assert.Null(saved.SetAnnotation(0, second with { Author = null }).Author);
    }

    [Fact]
    public void ChangesAndDeletionCanBeUndone()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var added = doc.AddAnnotation(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.Square, Bounds = new RectD(100, 100, 50, 50), Color = new RGBAColor(1, 0, 0), BorderWidth = 1,
        });
        doc.AddAnnotation(0, new PdfAnnotation { Type = PdfAnnotationType.Circle, Bounds = new RectD(300, 100, 50, 50), Color = RGBAColor.Black });

        var moved = doc.SetAnnotation(0, added with { Bounds = new RectD(200, 200, 80, 40), Color = new RGBAColor(0, 0, 1), BorderWidth = 5 });
        AssertClose(new RectD(200, 200, 80, 40), moved.Bounds);
        Assert.Equal(5, moved.BorderWidth);
        AssertClose(added.Bounds, doc.SetAnnotation(0, added).Bounds);

        var removed = doc.RemoveAnnotation(0, added.Id);
        Assert.Equal(PdfAnnotationType.Circle, Assert.Single(doc.GetAnnotations(0)).Type);
        doc.RestoreAnnotation(removed);
        Assert.Equal([added.Id], doc.GetAnnotations(0).Take(1).Select(a => a.Id));
        AssertClose(added.Bounds, doc.GetAnnotation(0, added.Id).Bounds);

        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal(2, saved.GetAnnotations(0).Count);
    }

    [Fact]
    public void IdenticalAnnotationsStaySeparateAfterSaving()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var square = new PdfAnnotation
        {
            Type = PdfAnnotationType.Square, Bounds = new RectD(100, 100, 50, 50), Color = RGBAColor.Black,
            Modified = DateTimeOffset.UnixEpoch.AddDays(1),
        };
        doc.AddAnnotation(0, square);
        doc.AddAnnotation(0, square);
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal(2, saved.GetAnnotations(0).Select(a => a.Id).Distinct().Count());
    }

    [Fact]
    public void AppearancesShowInRenderings()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(""));
        doc.AddAnnotation(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.Square, Bounds = new RectD(100, 100, 100, 100), Color = new RGBAColor(1, 0, 0),
            InteriorColor = new RGBAColor(0, 0, 1), BorderWidth = 8,
        });
        doc.AddAnnotation(0, new PdfAnnotation { Type = PdfAnnotationType.Highlight, Bounds = new RectD(300, 300, 100, 20), Color = new RGBAColor(1, 1, 0) });
        var page = doc.Render(0);
        Assert.Equal((255, 0, 0), TestPdf.Pixel(page, 103, 150)); // stroke inside the bounds
        Assert.Equal((0, 0, 255), TestPdf.Pixel(page, 150, 150));
        Assert.Equal((255, 255, 255), TestPdf.Pixel(page, 98, 150));
        var (r, g, b) = TestPdf.Pixel(page, 350, 310);
        Assert.True(r > 240 && g > 240 && b < 60, $"highlight {r} {g} {b}");

        var hidden = doc.Render(0, 1, new PdfRenderOptions { Annotations = false });
        Assert.Equal((255, 255, 255), TestPdf.Pixel(hidden, 150, 150));
        var skipped = doc.Render(0, 1, new PdfRenderOptions { Skip = [doc.GetAnnotations(0)[0].Id] });
        Assert.Equal((255, 255, 255), TestPdf.Pixel(skipped, 150, 150));
    }

    [Fact]
    public void RotatedPagesKeepUserSpaceCoordinates()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(""));
        doc.RotatePage(0, 90);
        var added = doc.AddAnnotation(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.Square, Bounds = new RectD(100, 200, 50, 30), Color = RGBAColor.Black,
            InteriorColor = RGBAColor.Black,
        });
        AssertClose(new RectD(100, 200, 50, 30), added.Bounds);
        var page = doc.Render(0); // 792 x 612: user (x, y) is shown at (y, x) from the top-left
        Assert.Equal((792, 612), (page.Width, page.Height));
        int i = page.Offset(215, 125);
        Assert.Equal(0, page.Pixels[i]);
    }
}
