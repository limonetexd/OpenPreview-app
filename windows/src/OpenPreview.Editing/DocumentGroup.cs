namespace OpenPreview.Editing;

/// <summary>One document shown in a window: an image or a PDF.</summary>
public sealed class GroupMember
{
    public GroupMember(ImageDocument image) => Image = image;
    public GroupMember(PdfDocumentModel pdf) => Pdf = pdf;

    public ImageDocument? Image { get; }
    public PdfDocumentModel? Pdf { get; }
    public bool IsPdf => Pdf is not null;
    public string DisplayName => Pdf?.DisplayName ?? Image!.DisplayName;
    public string? FilePath => Pdf is not null ? Pdf.FilePath : Image!.FilePath;
    public int PageCount => Pdf?.PageCount ?? Image!.Frames.Count;
    public bool IsEdited => Pdf?.IsEdited ?? Image!.IsEdited;
}

/// <summary>
/// The documents of one window. Preview opens files chosen together in one window, with the sidebar listing each
/// (PVDocumentController, DocumentWindowController members).
/// </summary>
public sealed class DocumentGroup
{
    private readonly List<GroupMember> _members = [];

    public IReadOnlyList<GroupMember> Members => _members;
    public int CurrentIndex { get; private set; } = -1;
    public GroupMember? Current => CurrentIndex >= 0 ? _members[CurrentIndex] : null;
    public bool IsGroup => _members.Count > 1;

    public void Add(GroupMember member)
    {
        _members.Add(member);
        if (CurrentIndex < 0) CurrentIndex = 0;
    }

    /// <summary>Swaps a member for a reloaded copy of it (Revert).</summary>
    public void Replace(GroupMember old, GroupMember now)
    {
        int i = _members.IndexOf(old);
        if (i >= 0) _members[i] = now;
    }

    public int IndexOf(GroupMember member) => _members.IndexOf(member);

    /// <summary>
    /// Puts the members in the given order (the tab strip's order after a drag); the shown member stays shown. False, and
    /// nothing changes, unless <paramref name="order"/> holds exactly the members of the group.
    /// </summary>
    public bool Reorder(IReadOnlyList<GroupMember> order)
    {
        if (order.Count != _members.Count || order.Distinct().Count() != order.Count || order.Any(m => !_members.Contains(m))) return false;
        var current = Current;
        _members.Clear();
        _members.AddRange(order);
        if (current is not null) CurrentIndex = _members.IndexOf(current);
        return true;
    }

    /// <summary>Index <paramref name="delta"/> places from the shown member, wrapping round (Ctrl+Tab); null with fewer than two members.</summary>
    public int? Cycle(int delta)
    {
        if (_members.Count < 2 || CurrentIndex < 0) return null;
        return ((CurrentIndex + delta) % _members.Count + _members.Count) % _members.Count;
    }

    public bool Select(int index)
    {
        if (index < 0 || index >= _members.Count || index == CurrentIndex) return false;
        CurrentIndex = index;
        return true;
    }

    /// <summary>Removes a member; when it was shown, the next one (else the previous) becomes current.</summary>
    public void Remove(GroupMember member)
    {
        int i = _members.IndexOf(member);
        if (i < 0) return;
        _members.RemoveAt(i);
        if (i < CurrentIndex) CurrentIndex--;
        else if (i == CurrentIndex && CurrentIndex >= _members.Count) CurrentIndex = _members.Count - 1;
    }

    /// <summary>"3 documents, 7 total pages" (windowSubtitleForDocument); null for a single document.</summary>
    public string? Subtitle => IsGroup ? $"{_members.Count} documents, {_members.Sum(m => m.PageCount)} total pages" : null;

    /// <summary>Go › Previous Item: the page before, continuing into the previous document.</summary>
    public (int Member, int Page)? PreviousItem(int page)
    {
        if (page > 0) return (CurrentIndex, page - 1);
        if (CurrentIndex <= 0) return null;
        return (CurrentIndex - 1, Math.Max(_members[CurrentIndex - 1].PageCount - 1, 0));
    }

    /// <summary>Go › Next Item.</summary>
    public (int Member, int Page)? NextItem(int page)
    {
        if (Current is not { } current) return null;
        if (page < current.PageCount - 1) return (CurrentIndex, page + 1);
        return CurrentIndex < _members.Count - 1 ? (CurrentIndex + 1, 0) : null;
    }
}
