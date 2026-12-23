using System.Text.Json;
using System.Text.Json.Serialization;

namespace VitraPdf.Core;

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>Use the Windows accent colour in place of the VitraPDF ink.</summary>
    public bool UseWindowsAccent { get; init; }

    // These default to on. They have setters because the generated JSON reader
    // gives a missing init-only property false, whatever its initialiser says.
    public bool RestoreSession { get; set; } = true;

    public bool KeepHistory { get; set; } = true;

    public PageColours PageColours { get; init; }

    /// <summary>Saving over a file first keeps the old one beside it as .bak.</summary>
    public bool KeepBackup { get; init; }

    /// <summary>Written into annotations as their author. Empty adds none.</summary>
    public string AuthorName { get; set; } = "";

    /// <summary>The release whose introduction was shown on the home page, so that it comes once.</summary>
    public string IntroSeen { get; set; } = "";

    /// <summary>Address of a timestamp server for certificate signatures. Empty asks none.</summary>
    public string TimestampServer { get; set; } = "";
}

/// <summary>Settings as a small JSON file. A missing or damaged file gives the defaults.</summary>
public sealed class SettingsStore(string folder)
{
    public string FilePath { get; } = Path.Combine(folder, "settings.json");

    public AppSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Writes beside the target and swaps, so a crash cannot leave half a file.</summary>
    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(folder);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, SettingsJson.Default.AppSettings));
        File.Move(temporary, FilePath, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
