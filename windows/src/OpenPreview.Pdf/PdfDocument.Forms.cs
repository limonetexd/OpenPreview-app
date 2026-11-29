using System.Runtime.InteropServices;

namespace OpenPreview.Pdf;

// Form fields. No PDF JavaScript is ever run, so calculated and validated fields keep what is typed.
public sealed partial class PdfDocument
{
    private const int FieldName = 0, FieldValue = 1, FieldOption = 2, FieldExport = 3, FieldLabel = 4, FieldSelected = 5;

    /// <summary>Form field widgets of a page, in drawing order.</summary>
    public unsafe IReadOnlyList<PdfWidget> GetWidgets(int page)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_widget_ids(o, d, page, out var ids, out var count));
            var list = new ReadOnlySpan<int>(ids, count).ToArray();
            Native.opdf_free(o, ids);
            return list.Select(id => ReadWidget(o, d, page, id)).ToList();
        });
    }

    public PdfWidget GetWidget(int page, int id)
    {
        CheckPage(page);
        return Run((o, d) => ReadWidget(o, d, page, id));
    }

    public void SetWidgetText(int page, int id, string value)
    {
        CheckPage(page);
        Run((o, d) => Check(o, Native.opdf_widget_set_text(o, d, page, id, value)));
    }

    /// <summary>Checks or unchecks a check box or radio button, as a click does.</summary>
    public void ToggleWidget(int page, int id)
    {
        CheckPage(page);
        Run((o, d) => Check(o, Native.opdf_widget_toggle(o, d, page, id)));
    }

    /// <summary>Selects options of a combo or list box by their export values.</summary>
    public unsafe void SetWidgetChoice(int page, int id, IReadOnlyList<string> values)
    {
        CheckPage(page);
        var pointers = new nint[values.Count];
        try
        {
            for (int i = 0; i < values.Count; i++) pointers[i] = Marshal.StringToCoTaskMemUTF8(values[i]);
            Run((o, d) =>
            {
                fixed (nint* p = pointers)
                    Check(o, Native.opdf_widget_set_choice(o, d, page, id, pointers.Length, (byte**)p));
            });
        }
        finally
        {
            foreach (var p in pointers) Marshal.FreeCoTaskMem(p);
        }
    }

    public PdfFieldState GetWidgetState(int page, int id)
    {
        var w = GetWidget(page, id);
        return new PdfFieldState(w.Type, w.Type is PdfWidgetType.ComboBox or PdfWidgetType.ListBox ? w.Selected : [w.Value]);
    }

    public void SetWidgetState(int page, int id, PdfFieldState state)
    {
        CheckPage(page);
        var first = state.Values.Count > 0 ? state.Values[0] : "";
        switch (state.Type)
        {
            case PdfWidgetType.CheckBox or PdfWidgetType.RadioButton:
                Run((o, d) => Check(o, Native.opdf_widget_set_button_value(o, d, page, id, first)));
                break;
            case PdfWidgetType.ComboBox or PdfWidgetType.ListBox:
                SetWidgetChoice(page, id, state.Values);
                break;
            case PdfWidgetType.Text:
                SetWidgetText(page, id, first);
                break;
            default:
                throw new PdfException("This field has no value to restore.");
        }
    }

    private static unsafe PdfWidget ReadWidget(nint o, nint d, int page, int id)
    {
        Check(o, Native.opdf_widget_get(o, d, page, id, out var info));
        var type = (PdfWidgetType)info.Type;

        string GetString(int which, int index = 0)
        {
            Check(o, Native.opdf_widget_get_string(o, d, page, id, which, index, out var s));
            return MuPdfThread.TakeString(o, s);
        }

        var options = new PdfChoice[info.OptionCount];
        for (int i = 0; i < options.Length; i++) options[i] = new PdfChoice(GetString(FieldOption, i), GetString(FieldExport, i));
        var selected = new string[info.SelectedCount];
        for (int i = 0; i < selected.Length; i++) selected[i] = GetString(FieldSelected, i);
        return new PdfWidget
        {
            Id = id,
            Type = type,
            Bounds = ToRect(info.Rect),
            Name = GetString(FieldName),
            Label = GetString(FieldLabel),
            Value = selected.Length > 0 ? selected[0] : GetString(FieldValue),
            IsOn = info.Checked != 0,
            FieldFlags = info.FieldFlags,
            MaxLength = info.MaxLength,
            Alignment = (PdfTextAlignment)Math.Clamp(info.Quadding, 0, 2),
            FontSize = info.FontSize,
            Options = options,
            Selected = selected,
        };
    }
}
