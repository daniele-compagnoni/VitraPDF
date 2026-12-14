using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VitraPdf.Core;
using Windows.System;
using Windows.UI;

namespace VitraPdf.App.Reader;

/// <summary>Filling forms: a control appears over the box being filled, and goes when done.</summary>
public sealed partial class ReaderView
{
    private static readonly SolidColorBrush FieldBrush = new(Color.FromArgb(0x26, 0x3D, 0x7B, 0xE0));

    private Control? _fieldControl;
    private (PageSlot Slot, FormBox Box)? _field;
    private Func<string?>? _fieldValue;

    /// <summary>The form boxes of a page. A copy of a page has none: a field cannot gain a second place.</summary>
    private IEnumerable<FormBox> BoxesOf(PageSlot slot)
    {
        if (!_inFile.TryGetValue(slot.Source, out var read)) return [];
        foreach (var other in _slots)
            if (other.Source == slot.Source && other.Page == slot.Page)
                return other == slot ? read.Boxes.Where(b => b.Page.Page == slot.Page) : [];
        return [];
    }

    private static bool Fillable(FormBox box) => !box.ReadOnly && box.Kind != FieldKind.Other;

    private IEnumerable<NormRect> FieldAreas(int page) =>
        page < _slots.Count ? BoxesOf(_slots[page]).Where(Fillable).Select(b => b.Area) : [];

    private FormBox? BoxAt(int page, float x, float y) =>
        page < _slots.Count ? BoxesOf(_slots[page]).LastOrDefault(b => Fillable(b) && b.Area.Contains(x, y)) : null;

    private string ValueOf(PageSlot slot, FormBox box) =>
        _session?.History.Current.Fields?.FirstOrDefault(f => f.Source == slot.Source && f.Name == box.Name)?.Value ?? box.Value;

    private void SetField(PageSlot slot, FormBox box, string value)
    {
        if (value != ValueOf(slot, box)) ReviseMarks(state => state.Fill(new FieldValue(slot.Source, box.Name, value)));
    }

    /// <summary>A click on a box: tick it, or open something to write in.</summary>
    private async void UseField(int page, FormBox box)
    {
        CloseField(keep: true);
        var slot = _slots[page];
        if (!await MayEditAsync(DocumentRights.FillForms) || page >= _slots.Count || _slots[page] != slot) return;
        if (box.Kind == FieldKind.Check) SetField(slot, box, ValueOf(slot, box) == box.OnState ? "Off" : box.OnState);
        else if (box.Kind == FieldKind.Radio) SetField(slot, box, box.OnState);
        else OpenField(slot, box);
    }

    private void OpenField(PageSlot slot, FormBox box)
    {
        int page = -1;
        for (int i = 0; i < _slots.Count && page < 0; i++)
            if (_slots[i] == slot) page = i;
        if (page < 0 || _layout is null || (Single && page != _current)) return;

        var value = ValueOf(slot, box);
        var area = box.Area.Turned(TurnOf(page));
        var on = BoxOf(page);
        double width = (area.Right - area.Left) * on.Width, height = (area.Bottom - area.Top) * on.Height;
        var name = box.Label.Length > 0 ? box.Label : box.Name;

        Control control;
        Func<string?> read;
        switch (box.Kind)
        {
            case FieldKind.Check or FieldKind.Radio:
                var tick = box.Kind == FieldKind.Check
                    ? (ToggleButton)new CheckBox { IsChecked = value == box.OnState }
                    : new RadioButton { IsChecked = value == box.OnState };
                tick.MinWidth = 0;
                tick.Content = null;
                tick.Click += (_, _) => SetField(slot, box, tick.IsChecked == true ? box.OnState : "Off");
                control = tick;
                read = () => null; // set as it is clicked
                break;
            case FieldKind.Combo or FieldKind.List:
                var choice = new ComboBox { IsEditable = box.Editable, ItemsSource = box.Options.ToList(), SelectedItem = box.Options.Contains(value) ? value : null };
                if (box.Editable && choice.SelectedItem is null) choice.Text = value;
                control = choice;
                read = () => box.Editable ? choice.Text : choice.SelectedItem as string;
                break;
            default:
                if (box.Password)
                {
                    var secret = new PasswordBox { Password = value, MaxLength = box.MaxLength };
                    control = secret;
                    read = () => secret.Password;
                    break;
                }
                var text = new TextBox
                {
                    Text = value.ReplaceLineEndings("\r"),
                    AcceptsReturn = box.Multiline,
                    TextWrapping = box.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    MaxLength = box.MaxLength,
                };
                text.Loaded += (_, _) => text.Select(text.Text.Length, 0);
                control = text;
                read = () => text.Text.ReplaceLineEndings("\n");
                break;
        }

        control.MinWidth = 0;
        control.MinHeight = 0;
        control.Width = Math.Max(width, box.Kind is FieldKind.Check or FieldKind.Radio ? 32 : 64);
        control.Height = Math.Max(height, 28);
        control.Padding = new Thickness(4, 2, 4, 2);
        control.RequestedTheme = ElementTheme.Light; // it sits on the page, which is white in both themes
        control.FontSize = Math.Clamp(box.Multiline ? 14 : height * 0.6, 11, 24);
        AutomationProperties.SetName(control, name);
        Canvas.SetLeft(control, on.X + area.Left * on.Width);
        Canvas.SetTop(control, on.Y + area.Top * on.Height - Math.Max(28 - height, 0) / 2);
        Canvas.SetZIndex(control, 10);
        control.PreviewKeyDown += OnFieldKey;
        control.LostFocus += OnFieldLostFocus;
        control.Loaded += (_, _) => control.Focus(FocusState.Keyboard);

        (_fieldControl, _field, _fieldValue) = (control, (slot, box), read);
        Surface.Children.Add(control);
        control.StartBringIntoView();
    }

    /// <summary>Takes the control away, keeping what was written in it unless asked not to.</summary>
    private void CloseField(bool keep)
    {
        if (_fieldControl is not { } control || _field is not var (slot, box)) return;
        var value = _fieldValue?.Invoke();
        (_fieldControl, _field, _fieldValue) = (null, null, null);
        control.LostFocus -= OnFieldLostFocus;
        control.PreviewKeyDown -= OnFieldKey;
        Surface.Children.Remove(control);
        if (keep && value is not null) SetField(slot, box, value);
    }

    private void OnFieldLostFocus(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, _fieldControl) || XamlRoot is null) return;
        // Focus inside the control, or in the list it drops down, is not leaving it.
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        if (focused is ComboBoxItem || _fieldControl is ComboBox { IsDropDownOpen: true }) return;
        for (var at = focused; at is not null; at = VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, _fieldControl)) return;
        CloseField(keep: true);
    }

    private void OnFieldKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            CloseField(keep: false);
            Scroller.Focus(FocusState.Programmatic);
        }
        else if (e.Key == VirtualKey.Enter && _field is { Box.Multiline: false } && _fieldControl is TextBox or PasswordBox)
        {
            CloseField(keep: true);
            Scroller.Focus(FocusState.Programmatic);
        }
        else if (e.Key == VirtualKey.Tab) StepField(Held(VirtualKey.Shift) ? -1 : 1);
        else return;
        e.Handled = true;
    }

    /// <summary>Goes to the next or previous box, across pages; from none, to the first on this page or after.</summary>
    private async void StepField(int step)
    {
        var all = new List<(int Page, FormBox Box)>();
        for (int page = 0; page < _slots.Count; page++)
            all.AddRange(BoxesOf(_slots[page]).Where(Fillable).Select(box => (page, box)));
        if (all.Count == 0) return;

        int at = _field is var (slot, current) ? all.FindIndex(f => _slots[f.Page] == slot && f.Box == current) : -1;
        int next = at < 0 ? Math.Max(all.FindIndex(f => f.Page >= _current), 0) : (at + step + all.Count) % all.Count;
        CloseField(keep: true);
        var (to, target) = all[next];
        var chosen = _slots[to];
        if (!await MayEditAsync(DocumentRights.FillForms) || to >= _slots.Count || _slots[to] != chosen) return;
        if (to != _current) Jump(new Place(to, Math.Max(target.Area.Turned(TurnOf(to)).Top - 0.2, 0)));
        // Once the view has got there.
        Later(() => OpenField(chosen, target));
    }

    /// <summary>The button for filling shows only for a document with something to fill.</summary>
    private void ShowFieldTools()
    {
        bool any = _inFile.Values.Any(read => read.Boxes.Any(Fillable));
        FillButton.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFillForm(object sender, RoutedEventArgs e)
    {
        UseTool(Tool.None);
        StepField(1);
    }
}
