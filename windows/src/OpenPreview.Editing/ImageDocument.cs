using System.Collections;
using PreviewCore;
using PreviewCore.Drawing;

namespace OpenPreview.Editing;

/// <summary>NSDocument save operations that matter for the list of writable types.</summary>
public enum SaveOperation { Save, SaveAs, Autosave, Export }

/// <summary>
/// Image file document (port of ImageDocument.swift, Preview's PVImageContainer): every frame of the file, edits with
/// named undo, and saving that keeps the original bytes (or rewrites only metadata) when no pixel changed.
/// Frames are replaced, never mutated in place, so the frame lists kept for undo stay valid.
/// </summary>
public sealed class ImageDocument
{
    public const string PngType = "public.png", JpegType = "public.jpeg", PdfType = "com.adobe.pdf";
    /// <summary>kCGImageDestinationLossyCompressionQuality, as stored in a frame's properties.</summary>
    public const string QualityKey = "kCGImageDestinationLossyCompressionQuality";

    private List<ImageFrame> _frames = [];
    private int _currentIndex;
    private ImageProperties _container = new();
    private Source? _source;

    /// <summary>The file as read, used to save without recompressing when the pixels are unchanged.</summary>
    private sealed record Source(byte[] Data, string? Type, RGBABuffer[] Bases, int FileOrientation, ImageProperties[] Properties);

    public ImageDocument(IImageCodec codec)
    {
        Codec = codec;
        UndoManager.Changed += (_, change) =>
        {
            // NSDocument's change count follows its undo manager.
            switch (change)
            {
                case UndoChange.Done: ChangeCount++; break;
                case UndoChange.Undone: ChangeCount--; break;
                case UndoChange.Redone: ChangeCount++; break;
            }
        };
    }

    /// <summary>A document made from pixels (New from Clipboard); a PNG, like the Swift convenience initialiser.</summary>
    public static ImageDocument FromImage(RGBABuffer image, IImageCodec codec, ImageProperties? properties = null, string? displayName = null)
    {
        var doc = new ImageDocument(codec) { FileType = PngType, DisplayName = displayName ?? "Untitled" };
        doc._frames = [new ImageFrame(image, properties?.Clone())];
        return doc;
    }

    public static ImageDocument Open(string path, IImageCodec codec)
    {
        var doc = new ImageDocument(codec);
        doc.Read(File.ReadAllBytes(path));
        doc.FilePath = Path.GetFullPath(path);
        doc.DisplayName = Path.GetFileName(path);
        return doc;
    }

    public IImageCodec Codec { get; }

    /// <summary>Renames or moves the file (File › Rename…, Move To…); never replaces another file.</summary>
    public void Relocate(string newPath)
    {
        if (FilePath is not { } old) throw new InvalidOperationException("The document has no file.");
        newPath = Path.GetFullPath(newPath);
        File.Move(old, newPath);
        FilePath = newPath;
        DisplayName = Path.GetFileName(newPath);
    }
    /// <summary>Draws markup text when flattening (DirectWrite in the app); without one, text is skipped.</summary>
    public ITextRasterizer? TextRasterizer { get; set; }
    public UndoManager UndoManager { get; } = new();

    public IReadOnlyList<ImageFrame> Frames => _frames;
    public string? FileType { get; set; }
    public string? FilePath { get; private set; }
    public string DisplayName { get; set; } = "Untitled";
    public int ChangeCount { get; private set; }
    public bool IsEdited => ChangeCount != 0;

    /// <summary>Posted after every change of frames or of the current frame (OPDocumentContentChanged).</summary>
    public event EventHandler? ContentChanged;

    public int CurrentIndex
    {
        get => _currentIndex;
        set { _currentIndex = value; Changed(); }
    }

    public ImageFrame? CurrentFrame => _currentIndex >= 0 && _currentIndex < _frames.Count ? _frames[_currentIndex] : null;

    // MARK: Reading and writing

    public void Read(byte[] data)
    {
        var decoded = Codec.Decode(data);
        _frames = decoded.Frames.Select(f => new ImageFrame(f)).ToList();
        _container = decoded.Container;
        FileType = decoded.Type;
        _source = new Source(data, decoded.Type, _frames.Select(f => f.Base).ToArray(), Codec.FileOrientation(data),
            _frames.Select(f => f.Properties.Clone()).ToArray());
        CurrentIndex = 0;
    }

    /// <summary>
    /// Original bytes, or a lossless rewrite (metadata or EXIF orientation only), when no pixel changed apart from a
    /// whole-image rotate/flip; null when the image must be re-encoded.
    /// </summary>
    internal byte[]? UnchangedPixelsData(string typeName)
    {
        if (_source is not { } s || typeName != s.Type || _frames.Count != s.Bases.Length || _frames.Any(f => f.HasEdits)) return null;
        bool gpsRemoved = false;
        for (int i = 0; i < _frames.Count; i++)
        {
            var original = s.Properties[i];
            var current = _frames[i].Properties;
            if (!PropertyEquality.AreEqual(Normalized(current), Normalized(original))) return null;
            bool had = HasValue(original, ImageProperties.GpsDictionary), has = HasValue(current, ImageProperties.GpsDictionary);
            if (had && !has) gpsRemoved = true;
            else if (had != has) return null;
        }
        var turns = s.Bases.Zip(_frames, (b, f) => ImageCodec.Orientation(b, f.Base)).ToArray();
        if (turns.All(t => t == 1)) return gpsRemoved ? Codec.CopyLosslessly(s.Data, removingGps: true) : s.Data;
        // Rotation/flip only: rewrite the EXIF orientation tag (single-frame JPEG/HEIC/HEIF, like Preview).
        if (_frames.Count != 1 || turns[0] is not int turn || !IsOrientationTagged(typeName)) return null;
        try
        {
            return Codec.CopyLosslessly(s.Data, gpsRemoved, ImageCodec.ComposeOrientation(s.FileOrientation, turn));
        }
        catch (PreviewException)
        {
            // HEIC/HEIF: rewriting irot/imir is not implemented (docs/PROGRESS.md, Known problems), so re-encode.
            return null;
        }
    }

    private static bool IsOrientationTagged(string type) => type is JpegType or "public.heic" or "public.heif";

    private static bool HasValue(ImageProperties p, string key) => p.TryGetValue(key, out var v) && v is not null;

    private static ImageProperties Normalized(ImageProperties p)
    {
        var copy = p.Clone();
        foreach (var key in (string[])[ImageProperties.PixelWidth, ImageProperties.PixelHeight, ImageProperties.Orientation, ImageProperties.GpsDictionary])
            copy.Remove(key);
        return copy;
    }

    public byte[] Data(string typeName)
    {
        if (UnchangedPixelsData(typeName) is { } same) return same;
        double quality = _frames.FirstOrDefault()?.Properties.TryGetValue(QualityKey, out var q) == true && q is IConvertible c ? c.ToDouble(null) : 0.85;
        return Codec.Encode(_frames.Select(f => f.DecodedForExport(Codec, TextRasterizer)).ToList(), typeName, quality, _container);
    }

    /// <summary>
    /// Preview (PVImageContainer writableTypesForSaveOperation:): every writable type, plus the best type when the file's
    /// own format can't be written. Save keeps the current type if it is writable.
    /// </summary>
    public IReadOnlyList<string> WritableTypes(SaveOperation operation)
    {
        var all = Codec.ExportFormats.Select(f => f.Identifier).ToList();
        if (operation is SaveOperation.Save or SaveOperation.Autosave)
            return FileType is { } t && all.Contains(t) ? [t] : [BestTypeForWriting];
        var best = BestTypeForWriting;
        return [best, .. all.Where(t => t != best)];
    }

    /// <summary>
    /// The document's own type if writable, else PNG when the image has transparency (PVImageContainer
    /// currentFormatCanWriteAlpha), else JPEG. "Has an alpha channel" is the decoder's HasAlpha flag or pixels made
    /// transparent by editing (inferred equivalent of CGImage alphaInfo).
    /// </summary>
    public string BestTypeForWriting
    {
        get
        {
            if (FileType is { } t && Codec.ExportFormats.Any(f => f.Identifier == t)) return t;
            bool alpha = _frames.Any(f => f.Properties.TryGetValue(ImageProperties.HasAlpha, out var a) && a is true || f.Base.HasTransparency());
            return alpha ? PngType : JpegType;
        }
    }

    /// <summary>True when Save can write the file in place (it has a path and its type is writable).</summary>
    public bool CanSaveInPlace => FilePath is not null && FileType is { } t && Codec.ExportFormats.Any(f => f.Identifier == t);

    public void Save()
    {
        if (!CanSaveInPlace) throw new PreviewException(PreviewErrorKind.Unwritable, "The document can't be saved in its own format.");
        WriteAtomically(FilePath!, Data(FileType!));
        ChangeCount = 0;
        Changed();
    }

    /// <summary>Saves to another file and type; the document then refers to that file.</summary>
    public void SaveAs(string path, string typeName)
    {
        var data = Data(typeName);
        WriteAtomically(path, data);
        FilePath = Path.GetFullPath(path);
        FileType = typeName;
        DisplayName = Path.GetFileName(path);
        ChangeCount = 0;
        Changed();
    }

    /// <summary>Writes to a new file in another format (File › Export); the document is unchanged.</summary>
    public void Export(string path, string typeName, double? quality)
    {
        WriteAtomically(path, Codec.Encode(_frames.Select(f => f.DecodedForExport(Codec, TextRasterizer)).ToList(), typeName, quality, _container));
    }

    private static void WriteAtomically(string path, byte[] data)
    {
        var full = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(temp, data);
        try
        {
            File.Move(temp, full, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    // MARK: Editing with undo

    /// <summary>Applies <paramref name="change"/> to a copy of one frame (default: current), registering an undoable snapshot.</summary>
    public bool Edit(string name, Func<ImageFrame, bool> change, int? frame = null)
    {
        int i = frame ?? _currentIndex;
        if (i < 0 || i >= _frames.Count) return false;
        var f = _frames[i].Clone();
        if (!change(f)) return false;
        var before = _frames.ToList();
        _frames = _frames.ToList();
        _frames[i] = f;
        RegisterUndo(before, name);
        Changed();
        return true;
    }

    /// <summary>Applies an edit to several frames as one undo step.</summary>
    public void Edit(string name, IEnumerable<int> frames, Func<ImageFrame, bool> change)
    {
        var before = _frames.ToList();
        var next = _frames.ToList();
        bool any = false;
        foreach (int i in frames)
        {
            if (i < 0 || i >= next.Count) continue;
            var f = next[i].Clone();
            if (change(f)) { next[i] = f; any = true; }
        }
        if (!any) return;
        _frames = next;
        RegisterUndo(before, name);
        Changed();
    }

    private void RegisterUndo(List<ImageFrame> snapshot, string name)
    {
        UndoManager.Register(name, () =>
        {
            var redo = _frames;
            _frames = snapshot.ToList();
            _currentIndex = Math.Min(_currentIndex, _frames.Count - 1);
            RegisterUndo(redo, name);
            Changed();
        });
    }

    public void Undo() => UndoManager.Undo();
    public void Redo() => UndoManager.Redo();

    /// <summary>Live update without undo (slider drags); <see cref="CommitAdjustments"/> registers one step afterwards.</summary>
    public void SetAdjustmentsLive(ColorAdjustments adjustments)
    {
        if (CurrentFrame is not { } f) return;
        var copy = f.Clone();
        copy.Adjustments = adjustments;
        _frames = _frames.ToList();
        _frames[_currentIndex] = copy;
        Changed();
    }

    public void CommitAdjustments(ColorAdjustments original, string name)
    {
        if (CurrentFrame is not { } f || f.Adjustments == original) return;
        var snapshot = _frames.ToList();
        var old = f.Clone();
        old.Adjustments = original;
        snapshot[_currentIndex] = old;
        RegisterUndo(snapshot, name);
    }

    public void MoveFrame(int from, int to)
    {
        if (from < 0 || from >= _frames.Count) return;
        var before = _frames.ToList();
        var next = _frames.ToList();
        var f = next[from];
        next.RemoveAt(from);
        next.Insert(Math.Min(to, next.Count), f);
        _frames = next;
        RegisterUndo(before, "Move");
        Changed();
    }

    public void DeleteFrames(IEnumerable<int> indexes)
    {
        var set = indexes.Where(i => i >= 0 && i < _frames.Count).Distinct().OrderByDescending(i => i).ToList();
        if (set.Count == 0 || set.Count >= _frames.Count) return;
        var before = _frames.ToList();
        var next = _frames.ToList();
        foreach (int i in set) next.RemoveAt(i);
        _frames = next;
        _currentIndex = Math.Min(_currentIndex, _frames.Count - 1);
        RegisterUndo(before, "Delete");
        Changed();
    }

    private void Changed() => ContentChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Deep equality of property dictionaries, like NSDictionary isEqual: numbers compare by value.</summary>
internal static class PropertyEquality
{
    public static bool AreEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a is ImageProperties da && b is ImageProperties db)
        {
            if (da.Count != db.Count) return false;
            foreach (var (k, v) in da)
                if (!db.TryGetValue(k, out var w) || !AreEqual(v, w)) return false;
            return true;
        }
        if (a is string sa) return b is string sb && sa == sb;
        if (a is byte[] ba) return b is byte[] bb && ba.AsSpan().SequenceEqual(bb);
        if (IsNumber(a) && IsNumber(b)) return Convert.ToDouble(a) == Convert.ToDouble(b);
        if (a is IList la && b is IList lb)
        {
            if (la.Count != lb.Count) return false;
            for (int i = 0; i < la.Count; i++) if (!AreEqual(la[i], lb[i])) return false;
            return true;
        }
        return a.Equals(b);
    }

    private static bool IsNumber(object o) => o is bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;
}
