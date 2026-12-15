using System.Globalization;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using Windows.System;

namespace VitraPdf.App.Reader;

/// <summary>The panel on the right: what the document is, what it says about itself, and its protection.</summary>
public sealed partial class ReaderView
{
    private enum Section { Information, Properties, Xml, Attachments, Labels, Security, Signatures }

    private DocumentDetails? _original; // what the file said before any edit
    private bool _fillingInspector;
    private int _fill; // the newest filling of the panel; older ones give up
    private Action? _takeTyping;

    /// <summary>Takes what is being typed in a field, before saving or asking about unsaved changes.</summary>
    internal void TakeTyping()
    {
        _takeTyping?.Invoke();
        CloseField(keep: true);
    }

    /// <summary>What the document will say about itself when saved.</summary>
    private DocumentProperties? CurrentProperties => _session?.History.Current.Properties ?? _original?.Properties;

    private Section ShownSection => (Section)Math.Max(SectionBox.SelectedIndex, 0);

    private void OnInspectorButton(object sender, RoutedEventArgs e) => ShowInspector(InspectorButton.IsChecked == true);

    private void ToggleInspector() => ShowInspector(InspectorButton.IsChecked != true);

    private void ShowInspector(bool show)
    {
        InspectorButton.IsChecked = show;
        Inspector.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        if (SectionBox.Items.Count == 0)
        {
            foreach (var section in Enum.GetValues<Section>()) SectionBox.Items.Add(Strings.Get("Section" + section));
            SectionBox.SelectedIndex = 0; // which fills the panel
        }
        else FillInspector();
    }

    private void OnSectionChanged(object sender, SelectionChangedEventArgs e) => FillInspector();

    private async void FillInspector()
    {
        if (Inspector.Visibility != Visibility.Visible) return;
        int fill = ++_fill;
        InspectorBody.Children.Clear();
        if (_session is null) return;
        var session = _session;
        var section = ShownSection;

        try
        {
            _original ??= await Program.InspectAsync(session.Original, CancellationToken.None);
        }
        catch (Exception error)
        {
            Log.Warning("The document's details could not be read: {Error}", error.GetType().Name);
        }
        if (_disposed || session != _session || fill != _fill) return;
        if (_original is null)
        {
            Line(Strings.Get("DetailsFailed"));
            return;
        }

        _fillingInspector = true;
        switch (section)
        {
            case Section.Information: await ShowInformationAsync(session, fill); break;
            case Section.Properties: ShowProperties(); break;
            case Section.Xml: ShowXml(); break;
            case Section.Attachments: ShowAttachments(); break;
            case Section.Labels: ShowLabels(); break;
            case Section.Security: ShowSecurity(); break;
            case Section.Signatures: await ShowSignaturesAsync(session, fill); break;
        }
        _fillingInspector = false;
    }

    // ---- building blocks ----

    private void Line(string text, bool quiet = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        if (quiet) block.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        InspectorBody.Children.Add(block);
    }

    private void Heading(string name)
    {
        var block = new TextBlock { Text = Strings.Get(name), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetHeadingLevel(block, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        InspectorBody.Children.Add(block);
    }

    private void Fact(string name, string value)
    {
        var pair = new StackPanel();
        pair.Children.Add(new TextBlock { Text = Strings.Get(name), FontSize = 12, Opacity = 0.7 });
        pair.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        InspectorBody.Children.Add(pair);
    }

    private Button Act(string name, Action action, Panel? into = null)
    {
        var button = new Button { Content = Strings.Get(name), HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => action();
        (into ?? InspectorBody).Children.Add(button);
        return button;
    }

    /// <summary>A field that is taken as soon as it is left, or Enter is pressed.</summary>
    private TextBox Field(string header, string value, Action<string> changed, Panel? into = null)
    {
        var box = new TextBox { Header = header, Text = value, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(box, header);
        var taken = box.Text; // as the box holds it, so that only typing counts as a change
        void Take()
        {
            if (box.Text == taken) return;
            taken = box.Text;
            changed(box.Text);
        }
        box.GotFocus += (_, _) => _takeTyping = Take;
        box.LostFocus += (_, _) => Take();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Take();
        };
        (into ?? InspectorBody).Children.Add(box);
        return box;
    }

    private void Choice(string header, IReadOnlyList<string> values, string value, Action<string> changed)
    {
        var box = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, header);
        foreach (var option in values) box.Items.Add(Strings.Get("Opening" + (option.Length == 0 ? "Default" : option)));
        box.SelectedIndex = Math.Max(values.ToList().IndexOf(value), 0);
        box.SelectionChanged += (_, _) =>
        {
            if (!_fillingInspector && box.SelectedIndex >= 0) changed(values[box.SelectedIndex]);
        };
        InspectorBody.Children.Add(box);
    }

    // ---- information ----

    private async Task ShowInformationAsync(EditSession session, int fill)
    {
        DocumentDetails details = _original!;
        try
        {
            details = await Program.InspectAsync(new SourceFile(session.FilePath, session.FilePassword), CancellationToken.None) ?? details;
        }
        catch (Exception error)
        {
            Log.Warning("The document's details could not be read: {Error}", error.GetType().Name);
        }
        if (_disposed || session != _session || fill != _fill) return;

        var file = new FileInfo(session.FilePath);
        Heading("InfoFile");
        Fact("InfoName", file.Name);
        Fact("InfoFolder", file.DirectoryName ?? "");
        if (file.Exists)
        {
            Fact("InfoSize", string.Format(Strings.Get("Bytes"), ReadableSize(file.Length), file.Length.ToString("N0", CultureInfo.CurrentCulture)));
            Fact("InfoModified", file.LastWriteTime.ToString("g", CultureInfo.CurrentCulture));
        }

        Heading("InfoDocument");
        Fact("InfoVersion", details.Version);
        Fact("InfoPages", _pages.Count.ToString(CultureInfo.CurrentCulture));
        if (_current < _pages.Count)
        {
            var size = _pages[_current];
            Fact("InfoPageSize", $"{size.Width * 25.4 / 72:F0} × {size.Height * 25.4 / 72:F0} mm");
        }
        string YesNo(bool value) => Strings.Get(value ? "Yes" : "No");
        Fact("InfoFastView", YesNo(details.Linearised));
        Fact("InfoSigned", YesNo(_rights.HasFlag(DocumentRights.Signed)));
        Fact("InfoProtected", YesNo(details.Encrypted));
        if (details.Encrypted)
        {
            var allowed = details.Allowed;
            var refused = new[] { ("MayPrintName", allowed.Print), ("MayCopyName", allowed.Copy), ("MayModifyName", allowed.Modify),
                    ("MayAssembleName", allowed.Assemble), ("MayCommentName", allowed.Comment), ("MayFillName", allowed.FillForms) }
                .Where(p => !p.Item2).Select(p => Strings.Get(p.Item1)).ToArray();
            Fact("InfoRestrictions", refused.Length == 0 ? Strings.Get("None") : string.Join(", ", refused));
        }

        Heading("InfoFonts");
        if (details.Fonts.Count == 0) Line(Strings.Get("None"), quiet: true);
        foreach (var font in details.Fonts)
            Line($"{(font.Name.Length > 0 ? font.Name : Strings.Get("Unnamed"))} · {font.Kind} · {Strings.Get(font.Embedded ? "Embedded" : "NotEmbedded")}");

        Heading("InfoHash");
        var hash = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Consolas"), Text = Strings.Get("Working") };
        InspectorBody.Children.Add(hash);
        try
        {
            hash.Text = await Task.Run(() =>
            {
                using var stream = new FileStream(session.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Convert.ToHexStringLower(SHA256.HashData(stream));
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            hash.Text = Strings.Get("None");
        }
    }

    private static string ReadableSize(long bytes) => bytes < 1024 ? $"{bytes} B"
        : bytes < 1024 * 1024 ? $"{bytes / 1024.0:F1} KB"
        : $"{bytes / (1024.0 * 1024):F1} MB";

    // ---- properties ----

    /// <summary>Makes one edit to what the document says about itself, as one step to undo.</summary>
    private async Task ChangeAsync(Func<DocumentProperties, DocumentProperties> change, bool refill = false)
    {
        if (!await MayEditAsync(DocumentRights.Modify) || CurrentProperties is not { } now)
        {
            FillInspector();
            return;
        }
        var next = change(now);
        var state = _session!.History.Current with { Properties = next.Equals(_original!.Properties) ? null : next };
        if (!_session.History.Do(state)) return;
        ShowEditState();
        if (refill) FillInspector();
    }

    /// <summary>Changes one of the fields that XMP also holds, keeping the two in step.</summary>
    private void ChangeEntry(string key, string value, bool refill = false) => _ = ChangeAsync(properties =>
    {
        var next = properties.With(key, value);
        return next.Xmp is null ? next : next with { Xmp = Xmp.Match(next.Xmp, next, key) };
    }, refill);

    private static readonly string[] PageLayouts = ["", "SinglePage", "OneColumn", "TwoPageLeft", "TwoPageRight", "TwoColumnLeft", "TwoColumnRight"];
    private static readonly string[] PageModes = ["", "UseNone", "UseOutlines", "UseThumbs", "UseAttachments", "FullScreen"];

    private void ShowProperties()
    {
        var properties = CurrentProperties!;
        var disagree = Xmp.Disagreements(properties);
        if (disagree.Count > 0)
        {
            InspectorBody.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Message = string.Format(Strings.Get("XmpDisagrees"), string.Join(", ", disagree.Select(k => Strings.Get("Field" + k)))),
            });
            Act("UseTheFields", () => _ = ChangeAsync(p => p with { Xmp = Xmp.Match(p.Xmp, p) }, refill: true));
            Act("UseTheXml", () => _ = ChangeAsync(p =>
            {
                var read = Xmp.Read(p.Xmp!);
                return disagree.Aggregate(p, (all, key) => all.With(key, read.GetValueOrDefault(key, "")));
            }, refill: true));
        }

        foreach (var key in DocumentProperties.StandardKeys)
        {
            bool date = key.EndsWith("Date", StringComparison.Ordinal);
            var value = properties[key];
            if (date && PdfDate.Parse(value) is { } when) value = when.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            var header = Strings.Get("Field" + key);
            Field(header, value, text =>
            {
                text = text.Trim();
                if (date && text.Length > 0)
                {
                    if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, out var parsed))
                    {
                        Tell(InfoBarSeverity.Warning, "BadDate");
                        FillInspector();
                        return;
                    }
                    text = PdfDate.Format(parsed);
                }
                ChangeEntry(key, text);
            });
        }

        Heading("CustomEntries");
        foreach (var entry in properties.Info.Where(e => !DocumentProperties.StandardKeys.Contains(e.Key)))
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var column = new StackPanel();
            Field(entry.Key, entry.Value, text => _ = ChangeAsync(p => p.With(entry.Key, text), refill: text.Length == 0), column);
            row.Children.Add(column);
            var remove = new Button { Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Bottom };
            AutomationProperties.SetName(remove, string.Format(Strings.Get("RemoveEntry"), entry.Key));
            remove.Click += (_, _) => _ = ChangeAsync(p => p.With(entry.Key, ""), refill: true);
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            InspectorBody.Children.Add(row);
        }
        var newKey = new TextBox { Header = Strings.Get("NewKey") };
        var newValue = new TextBox { Header = Strings.Get("NewValue") };
        InspectorBody.Children.Add(newKey);
        InspectorBody.Children.Add(newValue);
        Act("AddEntry", () =>
        {
            var key = newKey.Text.Trim().TrimStart('/');
            if (key.Length == 0 || newValue.Text.Length == 0 || DocumentProperties.StandardKeys.Contains(key)) Tell(InfoBarSeverity.Warning, "BadEntry");
            else _ = ChangeAsync(p => p.With(key, newValue.Text), refill: true);
        });

        Heading("WhenOpened");
        Field(Strings.Get("Language"), properties.Language, text => _ = ChangeAsync(p => p with { Language = text.Trim() }));
        Choice(Strings.Get("PageArrangement"), PageLayouts, properties.PageLayout, value => _ = ChangeAsync(p => p with { PageLayout = value }));
        Choice(Strings.Get("ShowOnOpen"), PageModes, properties.PageMode, value => _ = ChangeAsync(p => p with { PageMode = value }));

        Heading("Cleaning");
        Act("RemoveMetadata", () => _ = ChangeAsync(_ => DocumentProperties.Empty with { RemoveHidden = true }, refill: true));
        Line(Strings.Get("RemoveMetadataHint"), quiet: true);
    }

    // ---- XMP ----

    private void ShowXml()
    {
        var properties = CurrentProperties!;
        var box = new TextBox
        {
            AcceptsReturn = true, // before the text, which a one-line box would cut at its first line
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Height = 420,
            TextWrapping = TextWrapping.NoWrap,
            IsSpellCheckEnabled = false,
        };
        box.Text = properties.Xmp ?? "";
        AutomationProperties.SetName(box, Strings.Get("SectionXml"));
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var problem = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        InspectorBody.Children.Add(box);
        InspectorBody.Children.Add(problem);
        Act("ApplyXml", () =>
        {
            var xml = box.Text.Trim();
            var wrong = xml.Length == 0 ? null : Xmp.Problem(xml);
            problem.Message = wrong ?? "";
            problem.IsOpen = wrong is not null;
            if (wrong is null) _ = ChangeAsync(p => p with { Xmp = xml.Length == 0 ? null : xml }, refill: true);
        });
        Act("XmlFromFields", () => _ = ChangeAsync(p => p with { Xmp = Xmp.Match(p.Xmp, p) }, refill: true));
    }

    // ---- protection ----

    private const DocumentRights Everything = DocumentRights.Modify | DocumentRights.Assemble | DocumentRights.Copy;

    private void ShowSecurity()
    {
        var change = _session!.History.Current.Security;
        bool protectedThen = change is null ? _original!.Encrypted : !change.Remove;
        bool pending = change != _session.History.Saved.Security; // not yet in the file
        Line(Strings.Get(pending ? protectedThen ? "ProtectionWillChange" : "ProtectionWillGo"
            : protectedThen ? "IsProtected" : "IsNotProtected"));
        Act("SetProtection", SetProtection);
        if (protectedThen) Act("RemoveProtection", () => _ = SecureAsync(SecurityChange.None));
        Line(Strings.Get("ProtectionHint"), quiet: true);
    }

    /// <summary>Changing protection needs every permission, not just one of them.</summary>
    private async Task<bool> MaySecureAsync() => await MayEditAsync(_mayPrint ? Everything : Everything | DocumentRights.Modify);

    private async Task SecureAsync(SecurityChange change)
    {
        if (!await MaySecureAsync()) return;
        // Taking protection off a document that has none is no change at all.
        var wanted = change.Remove && !_original!.Encrypted ? null : change;
        if (_session!.History.Do(_session.History.Current with { Security = wanted })) ShowEditState();
        FillInspector();
    }

    private async void SetProtection()
    {
        if (!await MaySecureAsync()) return;
        var user = new PasswordBox { Header = Strings.Get("UserPassword") };
        var owner = new PasswordBox { Header = Strings.Get("NewOwnerPassword") };
        var fields = new StackPanel { Spacing = 8, Children = { user, owner } };
        CheckBox Allow(string name)
        {
            var box = new CheckBox { Content = Strings.Get(name), IsChecked = true };
            fields.Children.Add(box);
            return box;
        }
        fields.Children.Add(new TextBlock { Text = Strings.Get("AllowHeading"), Margin = new Thickness(0, 8, 0, 0) });
        var print = Allow("MayPrintName");
        var copy = Allow("MayCopyName");
        var modify = Allow("MayModifyName");
        var assemble = Allow("MayAssembleName");
        var comment = Allow("MayCommentName");
        var fill = Allow("MayFillName");

        if (!await AskAsync("SetProtectionTitle", new ScrollViewer { Content = fields, MaxHeight = 420 }, "Apply")) return;
        if (owner.Password.Length == 0 || owner.Password == user.Password)
        {
            Tell(InfoBarSeverity.Warning, "OwnerPasswordNeeded");
            return;
        }
        await SecureAsync(new SecurityChange(false, user.Password, owner.Password, print.IsChecked == true, copy.IsChecked == true,
            modify.IsChecked == true, assemble.IsChecked == true, comment.IsChecked == true, fill.IsChecked == true));
    }
}
