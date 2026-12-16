using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Signing;
using Path = System.IO.Path;

namespace VitraPdf.App.Reader;

/// <summary>Putting a signature on a page, signing with a certificate, and checking what is signed.</summary>
public sealed partial class ReaderView
{
    /// <summary>What was chosen in the certificate dialog, kept while the box for it is drawn.</summary>
    private sealed record SignChoice(X509Certificate2 Certificate, X509Certificate2Collection? Chain, string Name,
        string Reason, string Location, Uri? Timestamp);

    private SignaturePicture? _signature;
    private SignChoice? _signChoice;
    private bool _signBusy;

    // ---- the menu ----

    private void OnSignFlyoutOpening(object? sender, object e)
    {
        var panel = new StackPanel { Spacing = 4, Width = 280 };
        foreach (var (id, picture) in SavedSignatures()) panel.Children.Add(SignatureChoice(id, picture));

        Button Item(string name, Action run)
        {
            var button = new Button { Content = Strings.Get(name), HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                SignFlyout.Hide();
                run();
            };
            panel.Children.Add(button);
            return button;
        }
        Item("SignatureNew", () => _ = CreateSignatureAsync());
        panel.Children.Add(new MenuFlyoutSeparator());
        Item("SignCertificate", () => _ = SignWithCertificateAsync()).IsEnabled = _session is not null && !_signBusy;
        Item("SignCheck", ShowSignatureCheck).IsEnabled = _session is not null;
        SignFlyout.Content = panel;
    }

    private Grid SignatureChoice(long id, SignaturePicture picture)
    {
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bitmap = new WriteableBitmap(picture.Width, picture.Height);
        picture.ToBgra().AsBuffer().CopyTo(bitmap.PixelBuffer);
        var paper = new Border
        {
            Background = BrushOf(0xFFFFFF),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6),
            Child = new Image { Source = bitmap, Height = 40, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform },
        };
        var use = new Button { Content = paper, Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(use, Strings.Get("SignatureUse"));
        use.Click += (_, _) =>
        {
            SignFlyout.Hide();
            UseSignature(picture);
        };
        row.Children.Add(use);

        var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Stretch };
        AutomationProperties.SetName(remove, Strings.Get("SignatureDelete"));
        ToolTipService.SetToolTip(remove, Strings.Get("SignatureDelete"));
        remove.Click += async (_, _) =>
        {
            SignFlyout.Hide();
            if (!await AskAsync("SignatureDeleteTitle", new TextBlock { Text = Strings.Get("SignatureDeleteText"), TextWrapping = TextWrapping.Wrap }, "SignatureDelete")) return;
            Guard(() => Program.Library?.DeleteSignature(id));
        };
        Grid.SetColumn(remove, 1);
        row.Children.Add(remove);
        return row;
    }

    private static List<(long Id, SignaturePicture Picture)> SavedSignatures()
    {
        var saved = new List<(long, SignaturePicture)>();
        try
        {
            foreach (var (id, data) in Program.Library?.Signatures() ?? [])
                if (Protection.Open(data) is { } plain && SignaturePicture.FromBytes(plain) is { } picture) saved.Add((id, picture));
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            Log.Warning("Saved signatures could not be read: {Error}", error.GetType().Name);
        }
        return saved;
    }

    // ---- visual signatures ----

    private void UseSignature(SignaturePicture picture)
    {
        _signature = picture;
        UseTool(Tool.Signature);
        Tell(InfoBarSeverity.Informational, "SignaturePlace");
    }

    private async Task CreateSignatureAsync()
    {
        if (XamlRoot is null) return;
        var picture = await new SignatureMaker(XamlRoot, ActualTheme, PickAsync).ShowAsync();
        if (picture is null || _disposed) return;
        Guard(() =>
        {
            if (Protection.Close(picture.ToBytes()) is { } data) Program.Library?.AddSignature(data);
        });
        UseSignature(picture);
    }

    private void PlaceSignature(PageElement element, float x, float y)
    {
        if (_signature is not { } picture || element.Page >= _slots.Count) return;
        float aspect = (float)picture.Height / picture.Width;
        float width = Math.Min(160, 90 / aspect);
        var mark = Core.Mark.Added(_slots[element.Page].Ref, MarkKind.Signature, AreaAt(element, x, y, width, width * aspect, centred: true)) with
        {
            Picture = picture,
            Upright = element.Turn,
        };
        Notice.IsOpen = false;
        _ = PlacedAsync(mark);
    }

    private async Task PlacedAsync(Mark mark)
    {
        if (!await ReviseMarksAsync(state => state.Put(mark with { Author = Program.Settings.AuthorName ?? "" }))) return;
        // Held at once, so it can be moved or resized without looking for a tool.
        UseTool(Tool.Select);
        _picked = FindMark(mark);
        MarkAll();
    }

    // ---- certificate signatures ----

    private async Task SignWithCertificateAsync()
    {
        TakeTyping();
        if (_session is null || _saving || _signBusy) return;
        if (HasUnsavedChanges)
        {
            if (!await AskAsync("SignSaveTitle", new TextBlock { Text = Strings.Get("SignSaveText"), TextWrapping = TextWrapping.Wrap }, "SignSaveFirst")) return;
            if (!await SaveAsync() || _disposed || _session is null) return;
        }

        var (choice, visible) = await AskCertificateAsync();
        if (choice is null || _disposed) return;
        if (!visible)
        {
            await SignAsync(choice, 0, null);
            return;
        }
        UseTool(Tool.SignArea);
        _signChoice = choice;
        Tell(InfoBarSeverity.Informational, "SignDrawBox");
    }

    /// <summary>The box for a visible signature has been drawn.</summary>
    private void SignAreaDrawn(int page, NormRect area)
    {
        if (_signChoice is not { } choice || page >= _slots.Count) return;
        var slot = _slots[page];
        var size = SourceSize(slot).Turned(TurnOf(page));
        var seen = area.Turned(TurnOf(page));
        if ((seen.Right - seen.Left) * size.Width < 60 || (seen.Bottom - seen.Top) * size.Height < 20)
        {
            Tell(InfoBarSeverity.Warning, "SignBoxTooSmall");
            return;
        }
        _signChoice = null;
        UseTool(Tool.None);
        // Places are kept as the page's source shows them; the signer works on the file as saved.
        _ = SignAsync(choice, page, area.Turned(slot.Turn));
    }

    private async Task<(SignChoice? Choice, bool Visible)> AskCertificateAsync()
    {
        var certificates = OwnCertificates();
        var box = new ComboBox { Header = Strings.Get("SignWith"), HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = Strings.Get("SignNoCertificates") };
        foreach (var certificate in certificates)
            box.Items.Add(string.Format(Strings.Get("SignCertificateLine"), NameOf(certificate),
                certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true), certificate.NotAfter.ToString("d", CultureInfo.CurrentCulture)));
        if (certificates.Count > 0) box.SelectedIndex = 0;

        string? pfx = null;
        var password = new PasswordBox { Header = Strings.Get("SignPfxPassword"), Visibility = Visibility.Collapsed };
        var chosen = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        var browse = new Button { Content = Strings.Get("SignPfxChoose") };
        browse.Click += async (_, _) =>
        {
            var path = await PickAsync(async window =>
            {
                var picker = new FileOpenPicker(window);
                picker.FileTypeFilter.Add(".pfx");
                picker.FileTypeFilter.Add(".p12");
                return (await picker.PickSingleFileAsync())?.Path;
            });
            if (path is null) return;
            pfx = path;
            chosen.Text = Path.GetFileName(path);
            chosen.Visibility = password.Visibility = Visibility.Visible;
            box.IsEnabled = false;
        };

        var reason = new TextBox { Header = Strings.Get("SignReason"), MaxLength = 200 };
        var location = new TextBox { Header = Strings.Get("SignLocation"), MaxLength = 200 };
        var visible = new CheckBox { Content = Strings.Get("SignVisible"), IsChecked = true };
        var panel = new StackPanel { Spacing = 12, Width = 400, Children = { box, browse, chosen, password, reason, location, visible } };

        var server = TimestampServer();
        var stamp = new CheckBox();
        if (server is not null)
        {
            stamp.Content = new TextBlock { Text = string.Format(Strings.Get("SignTimestamp"), server.Host), TextWrapping = TextWrapping.Wrap };
            stamp.IsChecked = true;
            panel.Children.Add(stamp);
        }

        if (!await AskAsync("SignTitle", new ScrollViewer { Content = panel }, "SignContinue")) return (null, false);

        X509Certificate2 signer;
        X509Certificate2Collection? chain = null;
        if (pfx is not null)
        {
            try
            {
                chain = X509CertificateLoader.LoadPkcs12CollectionFromFile(pfx, password.Password);
            }
            catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
            {
                Tell(InfoBarSeverity.Warning, "SignBadPfx");
                return (null, false);
            }
            if (chain.FirstOrDefault(c => c.HasPrivateKey) is not { } own)
            {
                Tell(InfoBarSeverity.Warning, "SignBadPfx");
                return (null, false);
            }
            signer = own;
        }
        else if (box.SelectedIndex >= 0) signer = certificates[box.SelectedIndex];
        else
        {
            Tell(InfoBarSeverity.Warning, "SignNoKey");
            return (null, false);
        }

        return (new SignChoice(signer, chain, NameOf(signer), reason.Text.Trim(), location.Text.Trim(),
            stamp.IsChecked == true ? server : null), visible.IsChecked == true);
    }

    private static Uri? TimestampServer() =>
        Uri.TryCreate(Program.Settings.TimestampServer, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" ? address : null;

    private static string NameOf(X509Certificate2 certificate) => certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);

    /// <summary>The person's certificates in Windows that are in date and may sign documents.</summary>
    private static List<X509Certificate2> OwnCertificates()
    {
        var usable = new List<X509Certificate2>();
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var now = DateTime.Now;
            foreach (var certificate in store.Certificates)
            {
                var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault()?.KeyUsages;
                // A web server's certificate (such as the localhost one developer tools install) can sign, but it is nobody's signature.
                var forServer = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
                    .Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1"));
                if (certificate.HasPrivateKey && !forServer && certificate.NotBefore <= now && certificate.NotAfter >= now
                    && (usage is null || (usage & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) != 0))
                    usable.Add(certificate);
            }
        }
        catch (CryptographicException error)
        {
            Log.Warning("The certificate store could not be read: {Error}", error.GetType().Name);
        }
        return usable;
    }

    private async Task SignAsync(SignChoice choice, int page, NormRect? area)
    {
        if (_session is null || _saving || _signBusy || HasUnsavedChanges) return;
        var session = _session;
        var target = await PickTargetAsync($"{Path.GetFileNameWithoutExtension(_path)} - {Strings.Get("SignedName")}");
        if (target is null || _disposed || session != _session) return;
        if (string.Equals(target, session.FilePath, StringComparison.OrdinalIgnoreCase) || IsOpenElsewhere(target))
        {
            Tell(InfoBarSeverity.Warning, "SignNewName");
            return;
        }
        if (session.ChangedOutside)
        {
            Tell(InfoBarSeverity.Warning, "SaveChangedOutside");
            return;
        }

        var when = DateTimeOffset.Now;
        var lines = new List<string> { string.Format(Strings.Get("SignedByLine"), choice.Name), when.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture) };
        if (choice.Reason.Length > 0) lines.Add(choice.Reason);
        if (choice.Location.Length > 0) lines.Add(choice.Location);
        var request = new PrepareRequest(session.FilePath, session.FilePassword, "", when, choice.Name, choice.Reason, choice.Location, lines, page, area);

        _signBusy = true;
        Tell(InfoBarSeverity.Informational, "Signing");
        SignResult result;
        try
        {
            // Off the UI thread: a key on a card or behind a PIN can take as long as it likes.
            result = await Task.Run(() => DocumentSigner.SignAsync(Program.Signatures, request, target, choice.Certificate, choice.Chain,
                choice.Timestamp is { } server ? Sealer.Server(server) : null));
        }
        catch (Exception error)
        {
            Log.Error("Signing failed: {Error}", error.GetType().Name);
            result = SignResult.Failed;
        }
        finally
        {
            _signBusy = false;
        }
        if (_disposed) return;

        if (result != SignResult.Ok)
        {
            Tell(InfoBarSeverity.Error, "Sign" + result);
            return;
        }
        Notice.IsOpen = false;
        OpenRequested?.Invoke(target);
    }

    // ---- checking ----

    private void ShowSignatureCheck()
    {
        ShowInspector(true);
        SectionBox.SelectedIndex = (int)Section.Signatures;
    }

    private async Task ShowSignaturesAsync(VitraPdf.Qpdf.EditSession session, int fill)
    {
        Line(Strings.Get("SignatureChecking"), quiet: true);
        IReadOnlyList<SignatureReport>? reports = null;
        try
        {
            reports = await DocumentSigner.CheckAsync(Program.Signatures, session.FilePath, session.FilePassword);
        }
        catch (Exception error)
        {
            Log.Warning("Signatures could not be checked: {Error}", error.GetType().Name);
        }
        if (_disposed || session != _session || fill != _fill) return;

        InspectorBody.Children.Clear();
        if (reports is null)
        {
            Line(Strings.Get("SignatureCheckFailed"));
            return;
        }
        if (reports.Count == 0)
        {
            Line(Strings.Get("SignatureNone"));
            return;
        }
        if (HasUnsavedChanges) Line(Strings.Get("SignatureUnsaved"));

        foreach (var report in reports)
        {
            var severity = report.State switch
            {
                SignatureState.Intact => InfoBarSeverity.Success,
                SignatureState.AddedTo => InfoBarSeverity.Warning,
                SignatureState.Broken => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational,
            };
            InspectorBody.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = severity,
                Title = Strings.Get("SignatureState" + report.State),
                Message = Strings.Get("SignatureState" + report.State + "Text"),
            });
            if (report.Signer.Length > 0) Fact("SignatureSigner", report.Signer);
            if (report.Issuer.Length > 0) Fact("SignatureIssuer", report.Issuer);
            if (report.State is SignatureState.Intact or SignatureState.AddedTo)
                Line(Strings.Get(report.Trusted ? "SignatureTrusted" : "SignatureNotTrusted"), quiet: true);
            if (report.Time is { } time)
                Fact(report.Timestamped ? "SignatureTimeStamped" : "SignatureTimeClaimed", time.ToLocalTime().ToString("f", CultureInfo.CurrentCulture));
            if (report.Reason.Length > 0) Fact("SignReason", report.Reason);
            if (report.Location.Length > 0) Fact("SignLocation", report.Location);
            if (report.State == SignatureState.AddedTo)
            {
                long length = report.SignedLength;
                Act("SignatureOpenSigned", () => _ = SaveSignedVersionAsync(session, length));
            }
        }
    }

    /// <summary>The version a signature covers is the start of the file, up to where it ends.</summary>
    private async Task SaveSignedVersionAsync(VitraPdf.Qpdf.EditSession session, long length)
    {
        var target = await PickTargetAsync($"{Path.GetFileNameWithoutExtension(_path)} - {Strings.Get("AsSignedName")}");
        if (target is null || _disposed || session != _session) return;
        if (string.Equals(target, session.FilePath, StringComparison.OrdinalIgnoreCase) || IsOpenElsewhere(target))
        {
            Tell(InfoBarSeverity.Warning, "TargetInUse");
            return;
        }
        try
        {
            var bytes = await File.ReadAllBytesAsync(session.FilePath);
            if (length <= 0 || length > bytes.Length) throw new IOException();
            await Task.Run(() => SafeFile.Write(target, bytes.AsMemory(0, (int)length)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Tell(InfoBarSeverity.Warning, "ExtractFailed");
            return;
        }
        OpenRequested?.Invoke(target);
    }
}
