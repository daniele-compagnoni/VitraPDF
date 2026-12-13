using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;

namespace VitraPdf.App.Reader;

/// <summary>Attachments and page labels, in the inspector.</summary>
public sealed partial class ReaderView
{
    /// <summary>One change to the document other than to its pages, as one step to undo.</summary>
    private async Task ReviseAsync(DocumentRights needed, Func<EditState, EditState> change)
    {
        if (await MayEditAsync(needed) && _session!.History.Do(change(_session.History.Current))) ShowEditState();
        FillInspector();
    }

    // ---- attachments ----

    private IReadOnlyList<Attachment> CurrentAttachments => _session!.History.Current.Attachments ?? _original!.Attachments;

    private void ShowAttachments()
    {
        var files = CurrentAttachments;
        Act("AddAttachment", AddAttachment);
        if (files.Count == 0) Line(Strings.Get("NoAttachments"), quiet: true);
        foreach (var file in files)
        {
            var block = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
            block.Children.Add(new TextBlock { Text = file.Name, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            block.Children.Add(new TextBlock { Text = ReadableSize(file.Size), FontSize = 12, Opacity = 0.7 });
            Field(Strings.Get("Description"), file.Description, text => _ = ReviseAsync(DocumentRights.Modify, state =>
                state with { Attachments = CurrentAttachments.Select(a => a.Name == file.Name ? a with { Description = text.Trim() } : a).ToArray() }), block);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var save = Act("SaveAttachment", () => SaveAttachment(file), buttons);
            var remove = Act("RemoveAttachment", () => _ = ReviseAsync(DocumentRights.Modify, state =>
                state with { Attachments = CurrentAttachments.Where(a => a.Name != file.Name).ToArray() }), buttons);
            AutomationProperties.SetName(save, $"{Strings.Get("SaveAttachment")} {file.Name}");
            AutomationProperties.SetName(remove, $"{Strings.Get("RemoveAttachment")} {file.Name}");
            block.Children.Add(buttons);
            InspectorBody.Children.Add(block);
        }
    }

    private async void AddAttachment()
    {
        if (!await MayEditAsync(DocumentRights.Modify)) return;
        var path = await PickAsync(async window =>
        {
            var picker = new FileOpenPicker(window);
            picker.FileTypeFilter.Add("*");
            return (await picker.PickSingleFileAsync())?.Path;
        });
        if (path is null || _disposed || _session is null) return;

        string copy;
        long size;
        try
        {
            copy = _session.KeepCopy(path);
            size = new FileInfo(copy).Length;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("A file could not be attached: {Error}", error.GetType().Name);
            Tell(InfoBarSeverity.Warning, "AttachFailed");
            return;
        }

        var name = Path.GetFileName(path);
        for (int n = 2; CurrentAttachments.Any(a => a.Name == name); n++)
            name = $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}";
        await ReviseAsync(DocumentRights.Modify, state => state with { Attachments = [.. CurrentAttachments, new Attachment(name, "", size, copy)] });
    }

    private async void SaveAttachment(Attachment file)
    {
        if (!await MayEditAsync(DocumentRights.Copy)) return;
        // The name comes from inside the document: keep only a plain file name of it.
        var name = string.Concat(Path.GetFileName(file.Name).Split(Path.GetInvalidFileNameChars()));
        if (name.Length == 0) name = "attachment";
        var target = await PickAsync(async window =>
        {
            var picker = new FileSavePicker(window) { SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
            var extension = Path.GetExtension(name);
            picker.FileTypeChoices.Add(Strings.Get("AttachedFile"), new List<string> { extension.Length > 1 ? extension : ".bin" });
            return (await picker.PickSaveFileAsync())?.Path;
        });
        if (target is null || _disposed || _session is null) return;
        if (string.Equals(target, _path, StringComparison.OrdinalIgnoreCase) || IsOpenElsewhere(target))
        {
            Tell(InfoBarSeverity.Warning, "TargetInUse");
            return;
        }

        bool saved;
        try
        {
            if (file.Source is not null)
            {
                File.Copy(file.Source, target, overwrite: true);
                saved = true;
            }
            else saved = await Program.SaveAttachmentAsync(_session.Original, file.Name, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("An attachment could not be saved: {Error}", error.GetType().Name);
            saved = false;
        }
        Tell(saved ? InfoBarSeverity.Success : InfoBarSeverity.Warning, saved ? "AttachmentSaved" : "AttachmentNotSaved");
    }

    // ---- page labels ----

    private IReadOnlyList<LabelRange> CurrentLabels => _session!.History.Current.Labels ?? LabelRange.Follow(_original!.Labels, _slots);

    private void Relabel(Func<IReadOnlyList<LabelRange>, IEnumerable<LabelRange>> change) => _ = ReviseAsync(DocumentRights.Modify,
        state => state with { Labels = change(CurrentLabels).GroupBy(r => r.Start).Select(g => g.Last()).OrderBy(r => r.Start).ToArray() });

    private void ShowLabels()
    {
        var ranges = CurrentLabels;
        Line(Strings.Get("LabelsHint"), quiet: true);
        if (_current < _pages.Count)
            Line(string.Format(Strings.Get("LabelNow"), _current + 1, LabelRange.Label(ranges, _current)));
        Act("AddRange", () => Relabel(all => [.. all, new LabelRange(_current, "D")]));
        if (ranges.Count == 0) Line(Strings.Get("NoLabels"), quiet: true);

        foreach (var range in ranges)
        {
            var block = new StackPanel { Spacing = 4, Margin = new Thickness(0, 12, 0, 0) };
            block.Children.Add(new TextBlock
            {
                Text = string.Format(Strings.Get("RangeFrom"), range.Start + 1, LabelRange.Label(ranges, range.Start)),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });

            var style = new ComboBox { Header = Strings.Get("LabelStyle"), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(style, Strings.Get("LabelStyle"));
            foreach (var kind in LabelRange.Styles) style.Items.Add(Strings.Get("Style" + (kind.Length == 0 ? "None" : StyleName(kind))));
            style.SelectedIndex = Math.Max(Array.IndexOf(LabelRange.Styles, range.Style), 0);
            style.SelectionChanged += (_, _) =>
            {
                if (!_fillingInspector && style.SelectedIndex >= 0)
                    Relabel(all => all.Select(r => r.Start == range.Start ? r with { Style = LabelRange.Styles[style.SelectedIndex] } : r));
            };
            block.Children.Add(style);

            Field(Strings.Get("LabelPrefix"), range.Prefix, text => Relabel(all => all.Select(r => r.Start == range.Start ? r with { Prefix = text } : r)), block);
            Field(Strings.Get("LabelStart"), $"{range.Number}", text =>
            {
                if (int.TryParse(text, out var number) && number >= 1) Relabel(all => all.Select(r => r.Start == range.Start ? r with { Number = number } : r));
                else FillInspector();
            }, block);
            var remove = Act("RemoveRange", () => Relabel(all => all.Where(r => r.Start != range.Start)), block);
            AutomationProperties.SetName(remove, $"{Strings.Get("RemoveRange")} {range.Start + 1}");
            InspectorBody.Children.Add(block);
        }
    }

    /// <summary>Resource names cannot tell r from R.</summary>
    private static string StyleName(string style) => style switch
    {
        "D" => "Decimal",
        "r" => "RomanLower",
        "R" => "RomanUpper",
        "a" => "LettersLower",
        _ => "LettersUpper",
    };
}
