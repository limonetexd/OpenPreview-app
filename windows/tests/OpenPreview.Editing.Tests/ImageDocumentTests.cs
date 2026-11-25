using OpenPreview.Imaging;
using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

/// <summary>ImageDocument.swift: edits with named undo, change tracking, and saving without recompression.</summary>
public class ImageDocumentTests
{
    private static readonly IImageCodec Codec = WicImageCodec.Shared;

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static RGBABuffer Gradient(int w, int h, bool alpha = false)
    {
        var b = new RGBABuffer(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = b.Offset(x, y);
                b.Pixels[o] = (byte)(x * 255 / Math.Max(1, w - 1));
                b.Pixels[o + 1] = (byte)(y * 255 / Math.Max(1, h - 1));
                b.Pixels[o + 2] = (byte)((x + y) % 256);
                b.Pixels[o + 3] = alpha && x < w / 2 ? (byte)0 : (byte)255;
            }
        return b;
    }

    private static ImageDocument Opened(byte[] data)
    {
        var doc = new ImageDocument(Codec);
        doc.Read(data);
        return doc;
    }

    [Fact]
    public void EditRegistersANamedUndoAndRedo()
    {
        var doc = ImageDocument.FromImage(Gradient(4, 3), Codec);
        Assert.True(doc.Edit("Rotate Left", f => f.Rotate(clockwise: false)));
        Assert.Equal("Rotate Left", doc.UndoManager.UndoActionName);
        Assert.Equal(new SizeD(3, 4), doc.CurrentFrame!.PixelSize);
        doc.Undo();
        Assert.Equal(new SizeD(4, 3), doc.CurrentFrame!.PixelSize);
        Assert.False(doc.UndoManager.CanUndo);
        Assert.Equal("Rotate Left", doc.UndoManager.RedoActionName);
        doc.Redo();
        Assert.Equal(new SizeD(3, 4), doc.CurrentFrame!.PixelSize);
        Assert.Equal("Rotate Left", doc.UndoManager.UndoActionName);
    }

    [Fact]
    public void ChangeCountFollowsUndoAndRedo()
    {
        var doc = ImageDocument.FromImage(Gradient(4, 3), Codec);
        int notifications = 0;
        doc.ContentChanged += (_, _) => notifications++;
        Assert.False(doc.IsEdited);
        doc.Edit("Flip Horizontal", f => f.Flip(horizontal: true));
        Assert.True(doc.IsEdited);
        doc.Undo();
        Assert.False(doc.IsEdited);
        doc.Redo();
        Assert.True(doc.IsEdited);
        Assert.Equal(3, notifications);
    }

    [Fact]
    public void ANewEditAfterUndoClearsRedo()
    {
        var doc = ImageDocument.FromImage(Gradient(4, 3), Codec);
        doc.Edit("Rotate Left", f => f.Rotate(false));
        doc.Undo();
        doc.Edit("Flip Vertical", f => f.Flip(false));
        Assert.False(doc.UndoManager.CanRedo);
        Assert.Equal("Flip Vertical", doc.UndoManager.UndoActionName);
    }

    [Fact]
    public void AnEditThatChangesNothingRegistersNothing()
    {
        var doc = ImageDocument.FromImage(Gradient(4, 3), Codec);
        Assert.False(doc.Edit("Crop", _ => false));
        Assert.False(doc.UndoManager.CanUndo);
        Assert.False(doc.IsEdited);
    }

    [Fact]
    public void UndoSnapshotsDoNotShareMutableState()
    {
        var doc = ImageDocument.FromImage(Gradient(8, 8), Codec);
        var a = new MarkupShape(MarkupKind.Oval, new RectD(1, 1, 3, 3));
        doc.Edit("Add Oval", f => { f.Markup.Add(a); return true; });
        doc.Edit("Add Star", f => { f.Markup.Add(new MarkupShape(MarkupKind.Star, new RectD(2, 2, 3, 3))); return true; });
        doc.Edit("Remove Location Info", f => { f.Properties["Test"] = 1; return true; });
        doc.Undo();
        Assert.False(doc.CurrentFrame!.Properties.ContainsKey("Test"));
        doc.Undo();
        Assert.Equal(a, Assert.Single(doc.CurrentFrame!.Markup));
        doc.Undo();
        Assert.Empty(doc.CurrentFrame!.Markup);
    }

    [Fact]
    public void EditsApplyToTheCurrentFrameOnly()
    {
        var doc = Opened(Fixture("frames.tiff"));
        Assert.True(doc.Frames.Count > 1);
        var other = doc.Frames[1].PixelSize;
        doc.Edit("Rotate Right", f => f.Rotate(true));
        Assert.Equal(other, doc.Frames[1].PixelSize);
        doc.CurrentIndex = 1;
        doc.Edit("Rotate Right", f => f.Rotate(true));
        Assert.Equal(new SizeD(other.Height, other.Width), doc.Frames[1].PixelSize);
    }

    [Fact]
    public void DeletingFramesIsUndoableAndClampsTheCurrentIndex()
    {
        var doc = Opened(Fixture("frames.tiff"));
        int n = doc.Frames.Count;
        doc.CurrentIndex = n - 1;
        doc.DeleteFrames([n - 1]);
        Assert.Equal(n - 1, doc.Frames.Count);
        Assert.Equal(n - 2, doc.CurrentIndex);
        Assert.Equal("Delete", doc.UndoManager.UndoActionName);
        doc.Undo();
        Assert.Equal(n, doc.Frames.Count);
        doc.DeleteFrames(Enumerable.Range(0, n));   // can't delete every frame
        Assert.Equal(n, doc.Frames.Count);
    }

    [Fact]
    public void MovingAFrameIsUndoable()
    {
        var doc = Opened(Fixture("frames.tiff"));
        var first = doc.Frames[0];
        doc.MoveFrame(0, 2);
        Assert.Same(first, doc.Frames[2]);
        Assert.Equal("Move", doc.UndoManager.UndoActionName);
        doc.Undo();
        Assert.Same(first, doc.Frames[0]);
    }

    [Fact]
    public void LiveAdjustmentsBecomeOneUndoStep()
    {
        var doc = ImageDocument.FromImage(Gradient(4, 4), Codec);
        var original = doc.CurrentFrame!.Adjustments;
        doc.SetAdjustmentsLive(original with { Exposure = 0.5 });
        doc.SetAdjustmentsLive(original with { Exposure = 1 });
        Assert.False(doc.UndoManager.CanUndo);
        doc.CommitAdjustments(original, "Exposure Change");
        Assert.Equal("Exposure Change", doc.UndoManager.UndoActionName);
        Assert.True(doc.IsEdited);
        doc.Undo();
        Assert.Equal(original, doc.CurrentFrame!.Adjustments);
        doc.Redo();
        Assert.Equal(1, doc.CurrentFrame!.Adjustments.Exposure);
    }

    [Fact]
    public void CommittingUnchangedAdjustmentsDoesNothing()
    {
        var doc = ImageDocument.FromImage(Gradient(4, 4), Codec);
        doc.CommitAdjustments(doc.CurrentFrame!.Adjustments, "Exposure Change");
        Assert.False(doc.UndoManager.CanUndo);
    }

    // MARK: Saving

    [Fact]
    public void UnchangedDocumentSavesTheOriginalBytes()
    {
        var jpeg = Fixture("photo.jpg");
        var doc = Opened(jpeg);
        Assert.Equal("public.jpeg", doc.FileType);
        Assert.Equal(jpeg, doc.Data("public.jpeg"));
    }

    [Fact]
    public void RemovingGpsRewritesMetadataWithoutRecompressing()
    {
        var jpeg = Codec.Encode([new DecodedFrame(Gradient(64, 48), new ImageProperties
        {
            [ImageProperties.GpsDictionary] = new ImageProperties { ["Latitude"] = 12.5, ["LatitudeRef"] = "N" },
        })], "public.jpeg", 0.9);
        var doc = Opened(jpeg);
        Assert.NotNull(doc.CurrentFrame!.Properties.Nested(ImageProperties.GpsDictionary));
        doc.Edit("Remove Location Info", f => f.Properties.Remove(ImageProperties.GpsDictionary));
        var saved = doc.Data("public.jpeg");
        Assert.NotEqual(jpeg, saved);
        var before = Codec.Decode(jpeg).Frames[0].Image;
        var after = Codec.Decode(saved).Frames[0];
        Assert.True(after.Image.PixelsEqual(before));
        Assert.Null(after.Properties.Nested(ImageProperties.GpsDictionary));
    }

    [Fact]
    public void RotatingAJpegOnlyChangesTheOrientationTag()
    {
        var jpeg = Codec.Encode([new DecodedFrame(Gradient(64, 48), new ImageProperties())], "public.jpeg", 0.9);
        var doc = Opened(jpeg);
        doc.Edit("Rotate Right", f => f.Rotate(true));
        var saved = doc.Data("public.jpeg");
        Assert.InRange(saved.Length, jpeg.Length - 300, jpeg.Length + 300);
        var original = Codec.Decode(jpeg).Frames[0].Image;
        var expected = ImageOps.Rotate(original, clockwise: true).Image;
        Assert.True(Codec.Decode(saved).Frames[0].Image.PixelsEqual(expected));
    }

    [Fact]
    public void RotatingAPngReencodesTheRotatedPixels()
    {
        var png = Codec.Encode([new DecodedFrame(Gradient(20, 10, alpha: true), new ImageProperties())], "public.png");
        var doc = Opened(png);
        doc.Edit("Rotate Left", f => f.Rotate(false));
        var saved = Codec.Decode(doc.Data("public.png")).Frames[0].Image;
        var expected = ImageOps.Rotate(Codec.Decode(png).Frames[0].Image, clockwise: false).Image;
        Assert.True(saved.PixelsEqual(expected));
    }

    [Fact]
    public void MarkupIsFlattenedIntoTheSavedPixels()
    {
        var png = Codec.Encode([new DecodedFrame(Gradient(20, 20), new ImageProperties())], "public.png");
        var doc = Opened(png);
        doc.Edit("Add Rectangle", f =>
        {
            f.Markup.Add(new MarkupShape(MarkupKind.Rectangle, new RectD(0, 0, 20, 20)) { FillColor = RGBAColor.Black, LineWidth = 0 });
            return true;
        });
        var saved = Codec.Decode(doc.Data("public.png")).Frames[0].Image;
        Assert.Equal([0, 0, 0, 255], TestImages.Pixel(saved, 10, 10));
    }

    [Fact]
    public void RotatingAHeicFallsBackToReencoding()
    {
        if (!Codec.CanWrite("public.heic")) return;   // HEIF encoder missing on this system
        var heic = Codec.Encode([new DecodedFrame(Gradient(64, 48), new ImageProperties())], "public.heic", 0.9);
        var doc = Opened(heic);
        doc.Edit("Rotate Right", f => f.Rotate(true));
        var saved = Codec.Decode(doc.Data(doc.FileType!)).Frames[0].Image;
        Assert.Equal(48, saved.Width);
        Assert.Equal(64, saved.Height);
    }

    [Fact]
    public void SaveKeepsAWritableTypeOtherwiseTheBestOne()
    {
        var png = Codec.Encode([new DecodedFrame(Gradient(8, 8, alpha: true), new ImageProperties())], "public.png");
        var doc = Opened(png);
        Assert.Equal(["public.png"], doc.WritableTypes(SaveOperation.Save));
        var all = doc.WritableTypes(SaveOperation.SaveAs);
        Assert.Equal("public.png", all[0]);
        Assert.Equal(Codec.ExportFormats.Count, all.Count);

        // A document made from pixels (New from Clipboard) is a PNG, as in the Swift convenience initialiser.
        Assert.Equal("public.png", ImageDocument.FromImage(Gradient(8, 8), Codec).FileType);

        // Unwritable own type: PNG when the image has transparency, else JPEG (PVImageContainer currentFormatCanWriteAlpha).
        var opaque = ImageDocument.FromImage(Gradient(8, 8), Codec);
        opaque.FileType = "org.webmproject.webp";
        Assert.Equal("public.jpeg", opaque.BestTypeForWriting);
        Assert.Equal(["public.jpeg"], opaque.WritableTypes(SaveOperation.Save));
        var transparent = ImageDocument.FromImage(Gradient(8, 8, alpha: true), Codec);
        transparent.FileType = "org.webmproject.webp";
        Assert.Equal("public.png", transparent.BestTypeForWriting);
    }

    [Fact]
    public void SaveWritesTheFileAndClearsTheChangeCount()
    {
        var dir = Directory.CreateTempSubdirectory("op-doc-");
        try
        {
            var path = Path.Combine(dir.FullName, "a.png");
            File.WriteAllBytes(path, Codec.Encode([new DecodedFrame(Gradient(10, 6), new ImageProperties())], "public.png"));
            var doc = ImageDocument.Open(path, Codec);
            Assert.Equal("a.png", doc.DisplayName);
            doc.Edit("Rotate Left", f => f.Rotate(false));
            doc.Save();
            Assert.False(doc.IsEdited);
            var reread = ImageDocument.Open(path, Codec);
            Assert.Equal(new SizeD(6, 10), reread.CurrentFrame!.PixelSize);
            Assert.True(doc.UndoManager.CanUndo);   // undo history survives a save, as with NSDocument
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
