using System;
using System.IO;
using System.Linq;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Settings;
using TiaOpenness.Gui.Themes;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>
/// The preference file is read before the window exists, so it has to survive being absent,
/// truncated or edited by hand without stopping the app from starting. Every one of these
/// cases falls back to the system default rather than throwing.
/// </summary>
public sealed class UiSettingsTests : IDisposable
{
    [Fact]
    public void Native_cross_reference_consent_is_not_a_saved_preference()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, "nativeCrossReferencesAllowed=true\nlanguage=English\n");
        UiSettings.Load(_path).Save(_path);
        Assert.DoesNotContain("cross", File.ReadAllText(_path), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Native_cross_reference_consent_has_no_preference_setter()
    {
        Assert.DoesNotContain(typeof(UiSettings).GetProperties(), property => property.Name.Contains("CrossReference", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(UiSettings).GetMethods(), method => method.Name.Contains("CrossReference", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_preexisting_global_event_cannot_claim_the_local_instance()
    {
        var scope = "Workbench.Gui.Tests." + Guid.NewGuid().ToString("N");
        var sid = TiaMcp.Shared.ApprovalPipe.CurrentSid;
        using var global = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, @"Global\" + scope + "." + sid + ".Activate");
        using var local = new WorkbenchInstance(scope, () => { });
        Assert.True(local.IsFirst);
        Assert.False(global.WaitOne(0));
    }

    [Fact]
    public void Second_instance_signals_the_original_and_does_not_take_ownership()
    {
        using var activated = new System.Threading.ManualResetEventSlim();
        var scope = "Workbench.Gui.Tests." + Guid.NewGuid().ToString("N");
        using (var first = new WorkbenchInstance(scope, activated.Set))
        using (var second = new WorkbenchInstance(scope, () => throw new InvalidOperationException()))
        {
            string suffix = scope + "." + TiaMcp.Shared.ApprovalPipe.CurrentSid + ".Activate";
            using var local = System.Threading.EventWaitHandle.OpenExisting(@"Local\" + suffix);
            Assert.False(System.Threading.EventWaitHandle.TryOpenExisting(@"Global\" + suffix, out var global));
            global?.Dispose();
            Assert.True(first.IsFirst);
            Assert.False(second.IsFirst);
            Assert.True(activated.Wait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
        }
        using var reopened = new WorkbenchInstance(scope, activated.Set);
        Assert.True(reopened.IsFirst);
    }

    [Fact]
    public void A_new_instance_right_after_dispose_is_always_first()
    {
        var scope = "Workbench.Gui.Tests." + Guid.NewGuid().ToString("N");
        for (var i = 0; i < 2000; i++)
        {
            var first = new WorkbenchInstance(scope, () => { });
            var firstWasFirst = first.IsFirst;
            first.Dispose();
            Assert.True(firstWasFirst, "iteration " + i + " first");
            var again = new WorkbenchInstance(scope, () => { });
            var isFirst = again.IsFirst;
            again.Dispose();
            Assert.True(isFirst, "iteration " + i + " reopened");
        }
    }

    [Fact]
    public void Dispose_is_idempotent_and_safe_from_the_activation_callback()
    {
        var scope = "Workbench.Gui.Tests." + Guid.NewGuid().ToString("N");
        var twice = new WorkbenchInstance(scope, () => { });
        twice.Dispose();
        twice.Dispose();
        using var done = new System.Threading.ManualResetEventSlim();
        WorkbenchInstance? inner = null;
        inner = new WorkbenchInstance(scope, () => { inner!.Dispose(); done.Set(); });
        using (var second = new WorkbenchInstance(scope, () => { })) Assert.False(second.IsFirst);
        Assert.True(done.Wait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
        inner.Dispose();
    }

    [Fact]
    public void Locked_destination_preserves_previous_preferences_and_reports_failure()
    {
        var settings = new UiSettings { WorkbenchControlEnabled = false };
        Assert.Null(settings.Save(_path));
        var before = File.ReadAllBytes(_path);
        settings.WorkbenchControlEnabled = true;
        using (File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.NotNull(settings.Save(_path));
        Assert.Equal(before, File.ReadAllBytes(_path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_path)!));
        using (File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(UiSettings.Load(_path).WorkbenchControlEnabled);
    }

    [Theory]
    [InlineData("")]
    [InlineData("workbenchControlEnabled=tr")]
    [InlineData("broken\nworkbenchControlEnabled=True")]
    [InlineData("workbenchControlEnabled=True\nworkbenchControlEnabled=True")]
    public void Damaged_preferences_disable_control(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, content);
        Assert.False(UiSettings.Load(_path).WorkbenchControlEnabled);
    }

    // Nothing starts by itself unless an undamaged file says what to start.
    [Theory]
    [InlineData(null, false)]
    [InlineData("workbenchControlEnabled=True", false)]
    [InlineData("startServiceWithWorkbench=True\nstartServiceTarget=20;127.0.0.1;9000\nworkbenchControlEnabled=True", true)]
    [InlineData("startServiceWithWorkbench=True\nstartServiceTarget=20;127.0.0.1;9000\nworkbenchControlEnabled=False", true)]
    [InlineData("startServiceWithWorkbench=False\nstartServiceTarget=20;127.0.0.1;9000\nworkbenchControlEnabled=True", false)]
    [InlineData("startServiceWithWorkbench=yes\nstartServiceTarget=20;127.0.0.1;9000\nworkbenchControlEnabled=True", false)]
    [InlineData("startServiceWithWorkbench=True\nworkbenchControlEnabled=True", false)]
    [InlineData("startServiceWithWorkbench=True\nstartServiceTarget=20;127.0.0.1;0\nworkbenchControlEnabled=True", false)]
    [InlineData("startServiceWithWorkbench=True\nstartServiceTarget=20;127.0\nworkbenchControlEnabled=True", false)]
    [InlineData("startServiceWithWorkbench=True\nstartServiceWithWorkbench=True\nstartServiceTarget=20;127.0.0.1;9000\nworkbenchControlEnabled=True", false)]
    [InlineData("broken\nstartServiceWithWorkbench=True\nstartServiceTarget=20;127.0.0.1;9000\nworkbenchControlEnabled=True", false)]
    [InlineData("startServiceWithWorkbench=True\nstartServiceTarget=20;127.0.0.1;9000", false)]
    public void Starting_the_service_with_the_Workbench_needs_an_undamaged_yes(string? content, bool starts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (content != null) File.WriteAllText(_path, content);
        var loaded = UiSettings.Load(_path);
        Assert.Equal(starts, loaded.StartServiceWithWorkbench);
        if (starts) Assert.Equal(new ServiceStartTarget("20", "127.0.0.1", 9000), loaded.StartServiceTarget);
        Assert.Null(loaded.Save(_path));
        Assert.Equal(starts, UiSettings.Load(_path).StartServiceWithWorkbench);
    }

    // The switch is the last line Save writes. A file cut short before it must not turn a person's "off" back into the default "on".
    [Fact]
    public void A_file_that_lost_its_last_line_keeps_control_off()
    {
        Assert.Null(new UiSettings { WorkbenchControlEnabled = false, AutoCheckUpdates = false }.Save(_path));
        var lines = File.ReadAllLines(_path);
        Assert.Equal("workbenchControlEnabled=False", lines[^1]);
        File.WriteAllLines(_path, lines[..^1]);
        var loaded = UiSettings.Load(_path);
        Assert.False(loaded.WorkbenchControlEnabled);
        Assert.False(loaded.AutoCheckUpdates);
        File.Delete(_path);
        Assert.True(UiSettings.Load(_path).WorkbenchControlEnabled);
    }

    [Fact]
    public void Crash_report_displays_the_same_id_as_the_utc_redacted_log()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var message = App.CrashReport(new IOException("password=private-fixture"), _path);
        var first = File.ReadLines(_path).First().Split(' ');
        Assert.EndsWith("Z", first[0]);
        Assert.True(Guid.TryParseExact(first[1], "N", out _));
        Assert.Contains(first[1], message);
        Assert.DoesNotContain("private-fixture", File.ReadAllText(_path));
    }

    private readonly string _path = Path.Combine(
        Path.GetTempPath(), "tia-ui-settings-" + Guid.NewGuid().ToString("N"), "ui.settings");

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(_path);
        if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void Round_trips_both_choices()
    {
        new UiSettings { Language = AppLanguage.Chinese, Theme = AppTheme.Dark, Accent = AppAccent.Petrol }.Save(_path);

        var loaded = UiSettings.Load(_path);

        Assert.Equal(AppLanguage.Chinese, loaded.Language);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal(AppAccent.Petrol, loaded.Accent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Left_pane_preference_round_trips_and_defaults_open_for_existing_files(bool open)
    {
        new UiSettings { LeftPaneOpen = open }.Save(_path);
        Assert.Equal(open, UiSettings.Load(_path).LeftPaneOpen);
        File.WriteAllText(_path, "language=English");
        Assert.True(UiSettings.Load(_path).LeftPaneOpen);
    }

    [Fact]
    public void Save_creates_the_folder_it_needs()
    {
        new UiSettings().Save(_path);

        Assert.True(File.Exists(_path));
    }

    [Fact]
    public void A_missing_file_gives_the_system_defaults()
    {
        var loaded = UiSettings.Load(_path);

        Assert.Equal(Loc.FromSystem(), loaded.Language);
        Assert.Equal(AppTheme.Light, loaded.Theme);
        Assert.Equal(AppAccent.Cobalt, loaded.Accent);
    }

    [Fact]
    public void Junk_lines_are_skipped_and_the_good_ones_still_read()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllLines(_path,
        [
            "this line has no separator",
            "=orphaned value",
            "unknown=setting",
            "theme=Dark",
        ]);

        var loaded = UiSettings.Load(_path);

        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal(Loc.FromSystem(), loaded.Language);
    }

    [Fact]
    public void An_unrecognised_value_leaves_that_setting_at_its_default()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllLines(_path, ["language=Klingon", "theme=Neon", "accent=Magenta"]);

        var loaded = UiSettings.Load(_path);

        Assert.Equal(Loc.FromSystem(), loaded.Language);
        Assert.Equal(AppTheme.Light, loaded.Theme);
        Assert.Equal(AppAccent.Cobalt, loaded.Accent);
    }

    [Fact]
    public void Command_line_overrides_accept_named_palettes_and_ignore_undefined_numbers()
    {
        var settings = new UiSettings();
        App.ApplyCommandLineOverrides(["--theme", "dark", "--accent", "petrol"], settings);
        App.ApplyCommandLineOverrides(["--theme", "99", "--accent", "-1"], settings);
        Assert.Equal(AppTheme.Dark, settings.Theme);
        Assert.Equal(AppAccent.Petrol, settings.Accent);
    }

    [Fact]
    public void Legacy_auto_theme_maps_cleanly_to_light()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllLines(_path, ["theme=Auto"]);

        var loaded = UiSettings.Load(_path);

        Assert.Equal(AppTheme.Light, loaded.Theme);
    }

    [Fact]
    public void Values_are_read_case_insensitively_so_the_file_can_be_edited_by_hand()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllLines(_path, ["language=chinese", "theme=  light  "]);

        var loaded = UiSettings.Load(_path);

        Assert.Equal(AppLanguage.Chinese, loaded.Language);
        Assert.Equal(AppTheme.Light, loaded.Theme);
    }

    /// <summary>
    /// A path that cannot be written - a directory where the file should be - must not stop the
    /// window from closing.
    /// </summary>
    [Fact]
    public void An_unwritable_path_is_swallowed_rather_than_thrown()
    {
        Directory.CreateDirectory(_path);

        new UiSettings().Save(_path);
    }

    [Fact]
    public void Settings_and_configuration_use_the_shared_data_locations()
    {
        Assert.Equal(TiaMcp.Core.Protocol.Locations.DataLocations.Current.UiFilePath, UiSettings.FilePath);
        Assert.Equal(TiaMcp.Core.Protocol.Locations.DataLocations.Current.ConfigDirectory, TiaOpenness.Gui.Configuration.ConfigCore.StateDirectory);
    }

    [Fact]
    public void Core_and_gui_share_the_process_data_root_even_after_environment_changes()
    {
        var first = TiaMcp.Core.Protocol.Locations.DataLocations.Current.Root;
        string? previous = Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY");
        try
        {
            Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", Path.GetDirectoryName(_path));
            Assert.Equal(first, TiaMcp.Core.Protocol.Locations.DataLocations.Current.Root);
        }
        finally { Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", previous); }
        // Studio Core, the GUI and Logic compile no copy of their own: there is one process selection, override and log gate.
        Assert.Equal("TiaMcp.Core.Protocol", typeof(TiaMcp.Core.Protocol.Locations.DataLocations).Assembly.GetName().Name);
        foreach (var assembly in new[] { typeof(TiaOpenness.Core.Inspection.InspectionEngine).Assembly, typeof(UiSettings).Assembly,
            System.Reflection.Assembly.Load("TiaMcp.Logic") })
            foreach (var name in new[] {
                    "TiaMcp.Core.Protocol.Locations.DataLocations", "TiaMcp.Core.Protocol.Locations.DataLocationIOException",
                        "TiaMcp.Core.Protocol.Locations.BundleLayout",
                "TiaMcp.Core.Protocol.Locations.JournalRetention", "TiaMcp.Versioning.TiaVersionCatalog", "TiaMcp.Core.Protocol.Locations.BundleResource",
                "TiaMcp.Core.Protocol.Locations.BundleResourceUnavailableException", "TiaMcp.Core.Protocol.Locations.JournalCoverage",
                    "TiaMcp.Versioning.TiaVersionDescriptor" })
                Assert.Null(assembly.GetType(name, throwOnError: false));
        // The audit chain, the approval and online-target settings and the control pipe name are compiled only in the protocol library too.
        foreach (var assembly in new[] { typeof(TiaOpenness.Core.Inspection.InspectionEngine).Assembly, typeof(UiSettings).Assembly,
            System.Reflection.Assembly.Load("TiaMcp.Logic") })
            foreach (var name in new[] {
                    "TiaMcp.Core.Protocol.Audit.AuditRecord", "TiaMcp.Core.Protocol.Audit.AuditVerificationReport", "TiaMcp.Core.Protocol.Audit.AuditLog",
                "TiaMcp.Core.Protocol.Audit.AuditStartException", "TiaMcp.Core.Protocol.Audit.AuditInvocation", "TiaMcp.Core.Protocol.Audit.AuditCli",
                "TiaMcp.Core.Protocol.Settings.ApprovalSettings", "TiaMcp.Core.Protocol.Settings.OnlineTargetSettings",
                "TiaMcp.Core.Protocol.Settings.OnlineTargetSettingsChangedException", "TiaMcp.Core.Protocol.WorkbenchControlPipe" })
                Assert.Null(assembly.GetType(name, throwOnError: false));
    }
}
