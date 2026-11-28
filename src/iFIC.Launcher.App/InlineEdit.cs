using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace iFIC.Launcher.App;

internal static class InlineEdit
{
    internal static void Bind(TextBox box, string hint, Func<bool> save, Action cancel)
    {
        ToolTip.SetTip(box, hint);
        box.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key is not (Key.Enter or Key.Escape) ||
                (args.Key == Key.Enter && box.AcceptsReturn && args.KeyModifiers == KeyModifiers.Shift)) return;
            args.Handled = true;
            if (args.Key == Key.Escape) cancel();
            else if (!save()) return;
            Finish(box);
        }, RoutingStrategies.Tunnel);
    }

    // Returns a setter for defaults supplied by a picker or another form control.
    internal static Action<string?> TrackDraft(TextBox box, string hint)
    {
        var accepted = box.Text;
        Bind(box, hint, () => { accepted = box.Text; return true; }, () => box.Text = accepted);
        return value => box.Text = accepted = value;
    }

    internal static void Finish(TextBox box)
    {
        box.ClearSelection();
        if (box.IsKeyboardFocusWithin)
            TopLevel.GetTopLevel(box)?.FocusManager?.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);
    }
}

internal sealed class InlineNumber : NumericUpDown
{
    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    private TextBox? editor;
    private decimal? valueAtFocus;
    internal Func<bool>? Save { get; set; }
    internal Func<decimal?>? SavedValue { get; set; }

    internal InlineNumber(string hint)
    {
        ToolTip.SetTip(this, hint);
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (editor is not { } box || !box.IsKeyboardFocusWithin ||
                args.Key is not (Key.Enter or Key.Escape)) return;
            args.Handled = true;
            if (args.Key == Key.Escape)
            {
                Value = SavedValue is { } read ? read() : valueAtFocus;
            }
            else
            {
                if (!decimal.TryParse(box.Text, ParsingNumberStyle, NumberFormat, out var value) ||
                    (!ClipValueToMinMax && (value < Minimum || value > Maximum))) return;
                Value = Math.Clamp(value, Minimum, Maximum);
                if (Save?.Invoke() == false) return;
            }
            var text = Value?.ToString(FormatString, NumberFormat) ?? "";
            Text = box.Text = text;
            InlineEdit.Finish(box);
        }, RoutingStrategies.Tunnel);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (editor is not null) editor.GotFocus -= RememberValue;
        base.OnApplyTemplate(e);
        editor = e.NameScope.Find<TextBox>("PART_TextBox");
        if (editor is not null) editor.GotFocus += RememberValue;
    }

    private void RememberValue(object? sender, FocusChangedEventArgs args) => valueAtFocus = Value;
}
