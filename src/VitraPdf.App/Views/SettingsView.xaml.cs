using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.Core;
using Windows.System;

namespace VitraPdf.App.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        var settings = Program.Settings;
        ThemeBox.SelectedIndex = (int)settings.Theme;
        AccentSwitch.IsOn = settings.UseWindowsAccent;
        RestoreSwitch.IsOn = settings.RestoreSession;
        HistorySwitch.IsOn = settings.KeepHistory;
        BackupSwitch.IsOn = settings.KeepBackup;
        AuthorBox.Text = settings.AuthorName ?? "";
        TimestampBox.Text = settings.TimestampServer ?? "";
        VersionText.Text = typeof(SettingsView).Assembly.GetName().Version?.ToString(3) ?? "";
        ShowRegistration();
        if (Packaging.IsPackaged) // the package registers itself
        {
            OpenWithCard.Visibility = Visibility.Collapsed;
            DefaultCard.Description = Strings.Get("SettingsDefaultPackaged");
        }
    }

    public event EventHandler<AppSettings>? Changed;

    public event EventHandler? OpenLogsRequested;

    public event EventHandler? TourRequested;

    public event EventHandler? GuideRequested;

    private void OnReplayTour(object sender, RoutedEventArgs e) => TourRequested?.Invoke(this, EventArgs.Empty);

    private void OnOpenGuide(object sender, RoutedEventArgs e) => GuideRequested?.Invoke(this, EventArgs.Empty);

    public event EventHandler? ClearHistoryRequested;

    public event EventHandler? AddFolderRequested;

    private void OnAddFolder(object sender, RoutedEventArgs e) => AddFolderRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Picks a theme as if it had been chosen here, so the box keeps up.</summary>
    internal void ChooseTheme(ThemeChoice theme) => ThemeBox.SelectedIndex = (int)theme;

    private void Set(AppSettings settings)
    {
        if (settings != Program.Settings) Changed?.Invoke(this, settings);
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedIndex >= 0) Set(Program.Settings with { Theme = (ThemeChoice)ThemeBox.SelectedIndex });
    }

    private void OnBackupToggled(object sender, RoutedEventArgs e) => Set(Program.Settings with { KeepBackup = BackupSwitch.IsOn });

    private void OnTimestampChanged(object sender, RoutedEventArgs e)
    {
        var settings = Program.Settings with { };
        settings.TimestampServer = TimestampBox.Text.Trim();
        if (settings != Program.Settings) Set(settings);
    }

    private void OnAuthorChanged(object sender, RoutedEventArgs e)
    {
        // AuthorName is settable rather than init, so copy before changing it.
        var settings = Program.Settings with { };
        settings.AuthorName = AuthorBox.Text.Trim();
        if (settings != Program.Settings) Set(settings);
    }

    private void OnAccentToggled(object sender, RoutedEventArgs e) => Set(Program.Settings with { UseWindowsAccent = AccentSwitch.IsOn });

    // RestoreSession and KeepHistory are settable rather than init, so copy before changing them.
    private void OnRestoreToggled(object sender, RoutedEventArgs e)
    {
        var settings = Program.Settings with { };
        settings.RestoreSession = RestoreSwitch.IsOn;
        Set(settings);
    }

    private void OnHistoryToggled(object sender, RoutedEventArgs e)
    {
        var settings = Program.Settings with { };
        settings.KeepHistory = HistorySwitch.IsOn;
        Set(settings);
    }

    private async void OnClearHistory(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("ClearTitle"),
            Content = new TextBlock { Text = Strings.Get("ClearText"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get("ClearConfirm"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) ClearHistoryRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ShowRegistration() =>
        RegisterButton.Content = Strings.Get(FileRegistration.IsRegistered ? "RegisterRemove" : "RegisterAdd");

    private void OnRegister(object sender, RoutedEventArgs e)
    {
        if (FileRegistration.IsRegistered) FileRegistration.Remove();
        else FileRegistration.Add(Environment.ProcessPath!, Strings.Get("FileTypeName"));
        ShowRegistration();
    }

    private async void OnChooseDefault(object sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps?registeredAppUser=VitraPDF"));

    private void OnOpenLogs(object sender, RoutedEventArgs e) => OpenLogsRequested?.Invoke(this, EventArgs.Empty);
}
