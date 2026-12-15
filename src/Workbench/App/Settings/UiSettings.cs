using System;
using System.Text;
using System.IO;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Themes;

namespace TiaOpenness.Gui.Settings;

/// <summary>The service that starts together with the Workbench: the release and endpoint the user chose for it.</summary>
public sealed record ServiceStartTarget(string Release, string Address, int Port)
{
    public bool IsLocal => Address == Configuration.ConfigCore.LoopbackAddress;

    internal static ServiceStartTarget? Parse(string text) => text.Split(';') is [{ Length: > 0 } release, var address, var number]
        && System.Net.IPAddress.TryParse(address, out _)
        && int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int port)
        && port is > 0 and <= 65535 ? new(release, address, port) : null;
    public override string ToString() => FormattableString.Invariant($"{Release};{Address};{Port}");
}

/// <summary>
/// Preferences remembered between runs: language, theme, brand accent and rendering effects.
/// The editable key=value file preserves appearance preferences. Invalid files disable AI control.
/// </summary>
public sealed class UiSettings
{
    internal static TiaMcp.Core.Protocol.Locations.JournalRetention LoadRetention(string path) => TiaMcp.Core.Protocol.Locations.JournalRetention.Load(path);
    internal static void SaveRetention(string path, int fileSizeMb, int copies) => new TiaMcp.Core.Protocol.Locations.JournalRetention(fileSizeMb, copies)
        .Save(path);
    private const string LanguageKey = "language";
    private const string ThemeKey = "theme";
    private const string AccentKey = "accent";
    private const string AutoCheckUpdatesKey = "autoCheckUpdates";
    private const string StartServiceKey = "startServiceWithWorkbench", StartTargetKey = "startServiceTarget";

    public AppLanguage Language { get; set; } = Loc.FromSystem();

    public AppTheme Theme { get; set; } = AppTheme.Light;
    public AppAccent Accent { get; set; } = AppAccent.Cobalt;
    public LowEffectsMode LowEffects { get; set; } = LowEffectsMode.Auto;
    public bool LeftPaneOpen { get; set; } = true;
    public bool WorkbenchControlEnabled { get; set; } = true;
    /// <summary>Background update check at startup; a missing or unreadable value keeps it on.</summary>
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>Start the MCP service on this computer's own address when the Workbench starts. Off unless an undamaged file says on.</summary>
    public bool StartServiceWithWorkbench { get; set; }
    /// <summary>What that switch starts. A network address never starts by itself.</summary>
    public ServiceStartTarget? StartServiceTarget { get; set; }

    public static string FilePath { get; } = TiaMcp.Core.Protocol.Locations.DataLocations.Current.UiFilePath;

    public static UiSettings Load() => Load(FilePath);

    /// <summary>Tests pass an isolated path to exercise the round trip outside the user profile.</summary>
    public static UiSettings Load(string path)
    {
        var settings = new UiSettings();

        try
        {
            bool valid = true;
            bool? control = null, startService = null;

            foreach (var line in File.ReadAllLines(path, new UTF8Encoding(false, true)))
            {
                var split = line.IndexOf('=');
                if (split <= 0) { if (!string.IsNullOrWhiteSpace(line)) valid = false; continue; }

                var key = line[..split].Trim();
                var value = line[(split + 1)..].Trim();

                if (key == LanguageKey && Enum.TryParse<AppLanguage>(value, ignoreCase: true, out var language) && Enum.IsDefined(language))
                {
                    settings.Language = language;
                }
                else if (key == "lowEffects" && Enum.TryParse<LowEffectsMode>(value, true, out var effects) && Enum.IsDefined(effects))
                {
                    settings.LowEffects = effects;
                }
                else if (key == "workbenchControlEnabled")
                {
                    if (control.HasValue || !bool.TryParse(value, out var enabled)) valid = false;
                    else control = enabled;
                }
                else if (key == AutoCheckUpdatesKey)
                {
                    if (bool.TryParse(value, out var autoCheck)) settings.AutoCheckUpdates = autoCheck;
                }
                else if (key == StartServiceKey)
                {
                    if (startService.HasValue || !bool.TryParse(value, out var start)) valid = false;
                    else startService = start;
                }
                else if (key == StartTargetKey)
                {
                    if (settings.StartServiceTarget != null || ServiceStartTarget.Parse(value) is not { } target) valid = false;
                    else settings.StartServiceTarget = target;
                }
                else if (key == "leftPaneOpen" && bool.TryParse(value, out var leftPaneOpen))
                {
                    settings.LeftPaneOpen = leftPaneOpen;
                }
                else if (key == ThemeKey)
                {
                    if (string.Equals(value, "Auto", StringComparison.OrdinalIgnoreCase)) settings.Theme = AppTheme.Light;
                    else if (Enum.TryParse<AppTheme>(value, ignoreCase: true, out var theme) && Enum.IsDefined(theme)) settings.Theme = theme;
                    else valid = false;
                }
                else if (key == AccentKey && Enum.TryParse<AppAccent>(value, ignoreCase: true, out var accent) && Enum.IsDefined(accent))
                {
                    settings.Accent = accent;
                }
                else if (key is LanguageKey or ThemeKey or AccentKey or "lowEffects" or "leftPaneOpen") valid = false;
            }
            // Save writes the switch last, so a file without it may be one that lost its end: a person's "off" must not turn into "on".
            settings.WorkbenchControlEnabled = valid && control == true;
            // The same rule: only a whole file starts something by itself.
            settings.StartServiceWithWorkbench = valid && control.HasValue && startService == true && settings.StartServiceTarget != null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return settings; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            settings.WorkbenchControlEnabled = false;
        }

        return settings;
    }

    public string? Save() => Save(FilePath);

    public string? Save(string path)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
            {
                writer.WriteLine($"{LanguageKey}={Language}");
                writer.WriteLine($"{ThemeKey}={Theme}");
                writer.WriteLine($"{AccentKey}={Accent}");
                writer.WriteLine($"leftPaneOpen={LeftPaneOpen}");
                writer.WriteLine($"lowEffects={LowEffects}");
                writer.WriteLine($"{AutoCheckUpdatesKey}={AutoCheckUpdates}");
                writer.WriteLine($"{StartServiceKey}={StartServiceWithWorkbench}");
                if (StartServiceTarget != null) writer.WriteLine($"{StartTargetKey}={StartServiceTarget}");
                writer.WriteLine($"workbenchControlEnabled={WorkbenchControlEnabled}");
                writer.Flush();
                file.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Loc.Current.T("Common.IoFailed", error.Message);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning("Preference temp cleanup failed: {0}", error.Message); }
        }
    }
}
