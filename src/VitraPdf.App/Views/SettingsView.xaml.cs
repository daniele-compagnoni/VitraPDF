using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.Core;
using Windows.System;

namespace VitraPdf.App.Views;

public sealed partial class SettingsView : UserControl
{
    private AppSettings _settings;

    public SettingsView(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        ThemeBox.SelectedIndex = (int)settings.Theme;
        AccentSwitch.IsOn = settings.UseWindowsAccent;
        VersionText.Text = typeof(SettingsView).Assembly.GetName().Version?.ToString(3) ?? "";
        ShowRegistration();
    }

    public event EventHandler<AppSettings>? Changed;

    public event EventHandler? OpenLogsRequested;

    private void Set(AppSettings settings)
    {
        if (settings == _settings) return;
        _settings = settings;
        Changed?.Invoke(this, settings);
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedIndex >= 0) Set(_settings with { Theme = (ThemeChoice)ThemeBox.SelectedIndex });
    }

    private void OnAccentToggled(object sender, RoutedEventArgs e) => Set(_settings with { UseWindowsAccent = AccentSwitch.IsOn });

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
