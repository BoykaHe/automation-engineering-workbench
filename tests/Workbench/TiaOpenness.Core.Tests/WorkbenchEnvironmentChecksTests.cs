using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Versioning;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Core.Environment;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class WorkbenchEnvironmentChecksTests
{
    [Theory]
    [InlineData("14sp1")][InlineData("15.1")][InlineData("16")][InlineData("17")]
    [InlineData("18")][InlineData("19")][InlineData("20")][InlineData("21")]
    public void Every_host_requires_its_shared_runtime_dependency(string release)
    {
        string root = Path.GetFullPath("fixture-bundle");
        var required = EnvironmentBundleFiles.Required(root, release).ToArray();
        string directory = Path.GetDirectoryName(EnvironmentBundleFiles.Host(root, release));
        Assert.Contains(Path.Combine(directory, "TiaMcp.Runtime.dll"), required);
        Assert.Equal(required.Length, required.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("14sp1")][InlineData("15.1")][InlineData("16")][InlineData("17")]
    [InlineData("18")][InlineData("19")][InlineData("20")][InlineData("21")]
    public void Readiness_uses_the_selected_host_and_does_not_borrow_another_release(string release)
    {
        var fixture = new ProbeFixture(); fixture.Context.ReleaseKey = release;
        string host = EnvironmentBundleFiles.Host(fixture.Context.BundleRoot, release);
        fixture.Sources.FileExists = path => path == host;
        Assert.Equal(EnvironmentFindingStatus.Pass, fixture.Check("openness-readiness").Status);
        fixture.Sources.FileExists = path => path != host;
        Assert.Equal(EnvironmentFindingStatus.Unknown, fixture.Check("openness-readiness").Status);
        fixture.Context.ReleaseKey = null;
        Assert.Equal(EnvironmentFindingStatus.Pass, fixture.Check("openness-readiness").Status);
    }

    [Theory]
    [InlineData("D:(A;;GX;;;WD)", true)]
    [InlineData("D:(A;;GA;;;WD)", true)]
    [InlineData("D:(A;;GR;;;WD)", false)]
    [InlineData("D:(A;;GX;;;BA)", false)]
    [InlineData("D:(D;;GX;;;WD)(A;;GX;;;WD)", false)]
    [InlineData("D:(D;;GA;;;WD)(A;;GX;;;WD)", false)]
    [InlineData("D:", false)]
    public void URL_reservation_requires_current_principal_execute_permission_and_honours_denial(string sddl, bool allowed)
        => Assert.Equal(allowed, WindowsEnvironmentSources.UrlAclAllows(sddl, sid => sid.Value == "S-1-1-0"));

    public static IEnumerable<object[]> Checks => WorkbenchEnvironmentChecks.Ids.Where(id => id != "confirmation").Select(id => new object[] { id });
    // A TIA Portal of another user is guidance (Warn), never a Fail: tia-process-user has its own cases below.
    public static IEnumerable<object[]> FailingChecks => Checks.Where(row => (string)row[0] != "tia-process-user");

    [Theory]
    [MemberData(nameof(Checks))]
    public void Every_check_passes_with_complete_facts(string id)
    {
        var fixture = new ProbeFixture();
        Assert.Equal(EnvironmentFindingStatus.Pass, fixture.Check(id).Status);
    }

    [Theory]
    [MemberData(nameof(FailingChecks))]
    public void Every_check_fails_with_missing_or_conflicting_facts(string id)
    {
        var fixture = new ProbeFixture();
        if (id == "installations") fixture.Report.Installations.Clear();
        else if (id is "membership" or "framework" or "openness-readiness") fixture.Report.Checks
            .Single(c => c.Id == (id == "membership" ? "TIA-GROUP" : id == "framework" ? "ENV-NETFX" : "TIA-INSTALL")).Status = CheckStatus.Fail;
        else if (id == "runtime" || id.StartsWith("engine-")) fixture.Sources.FileExists = _ => false;
        else if (id == "data") fixture.Sources.Writable = _ => false;
        else if (id == "port") fixture.Sources.PortOwners = _ => [new("127.0.0.1:8765", 12, "expected-host", null)];
        else if (id == "url") fixture.Sources.UrlReserved = _ => false;
        else if (id == "firewall") fixture.Sources.FirewallAllowed = _ => false;
        else if (id == "proxy-remote") fixture.Sources.ProxyConnection = _ => new(id, EnvironmentFindingStatus.Fail, "Fail");
        else if (id == "openness-allowlist") fixture.Sources.AllowListEntry = _ => null;
        Assert.Equal(EnvironmentFindingStatus.Fail, fixture.Check(id).Status);
    }

    [Theory]
    [MemberData(nameof(Checks))]
    public void Every_check_preserves_unknown_when_inspection_is_denied(string id)
    {
        var fixture = new ProbeFixture();
        if (id is "installations" or "membership" or "openness-readiness" or "framework") fixture.Sources.Doctor = () =>
            throw new UnauthorizedAccessException("denied");
        else if (id == "runtime" || id.StartsWith("engine-")) fixture.Sources.FileExists = _ => throw new UnauthorizedAccessException("denied");
        else if (id == "data") fixture.Sources.Writable = _ => throw new UnauthorizedAccessException("denied");
        else if (id == "port") fixture.Sources.PortOwners = _ => throw new UnauthorizedAccessException("denied");
        else if (id == "url") fixture.Sources.UrlReserved = _ => null;
        else if (id == "firewall") fixture.Sources.FirewallAllowed = _ => null;
        else if (id == "proxy-remote") fixture.Sources.ProxyConnection = _ => throw new UnauthorizedAccessException("denied");
        else if (id == "openness-allowlist") fixture.Sources.AllowListEntry = _ => throw new UnauthorizedAccessException("denied");
        else if (id == "tia-process-user") fixture.Sources.PortalOwners = () => throw new UnauthorizedAccessException("denied");
        Assert.Equal(EnvironmentFindingStatus.Unknown, fixture.Check(id).Status);
    }

    // P8-81c F6: the Openness firewall AllowList check against a synthetic registry view (read only).
    [Fact]
    public void AllowList_values_follow_the_firewall_topic_format()
    {
        var entry = OpennessAllowList.Expected(@"C:\Program Files\CustomerApplication\bin\CustomerApplication.exe",
            new DateTime(2025, 6, 10, 15, 9, 44, 406, DateTimeKind.Utc), Convert.FromBase64String("0rXRKUCNzMWHOMFrT52OwXzqJef10ran4UykTeBraaY="));
        Assert.Equal("2025/06/10 15:09:44.406", entry.DateModified);
        Assert.Equal("0rXRKUCNzMWHOMFrT52OwXzqJef10ran4UykTeBraaY=", entry.FileHash);
        Assert.Equal(@"C:\Program Files\CustomerApplication\bin\CustomerApplication.exe", entry.Path);
        Assert.Throws<ArgumentException>(() => OpennessAllowList.Expected("x.exe", new DateTime(2025, 6, 10, 15, 9, 44, DateTimeKind.Local), new byte[32]));
        Assert.Equal(@"SOFTWARE\Siemens\Automation\Openness\AllowList", OpennessAllowList.RegistryKey);
    }

    [Theory]
    [InlineData("match")] [InlineData("missing")] [InlineData("path")] [InlineData("date")] [InlineData("hash")]
    public void AllowList_check_names_each_worker_and_the_administrator_steps(string state)
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations = TiaVersionCatalog.Runnable.Select(v => new OpennessInstallation { Version = v.ApiVersion }).ToList();
        string target = Path.GetFileName(fixture.Workers()[0]);
        var allowed = fixture.Sources.AllowListEntry;
        fixture.Sources.AllowListEntry = name =>
        {
            var entry = allowed(name);
            if (name != target) return entry;
            return state switch
            {
                "missing" => null,
                "path" => new AllowListEntry { Path = entry.Path + ".old", DateModified = entry.DateModified, FileHash = entry.FileHash },
                "date" => new AllowListEntry { Path = entry.Path, DateModified = "2020/01/01 00:00:00.000", FileHash = entry.FileHash },
                "hash" => new AllowListEntry { Path = entry.Path, DateModified = entry.DateModified, FileHash = Convert.ToBase64String(new byte[32]) },
                _ => entry,
            };
        };
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(state == "match" ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, finding.Status);
        foreach (var worker in fixture.Workers()) Assert.Contains(Path.GetFileName(worker), finding.Evidence);
        if (state == "match") { Assert.DoesNotContain("Windows Registry Editor", finding.Evidence); return; }
        Assert.Contains(target + ": " + (state == "missing" ? "no AllowList entry" : "AllowList entry differs (" + state + ")"), finding.Evidence);
        Assert.Contains("[HKEY_LOCAL_MACHINE\\SOFTWARE\\Siemens\\Automation\\Openness\\AllowList\\" + target + "\\Entry]", finding.Evidence);
        Assert.Contains("\"DateModified\"=\"2026/10/19 13:09:44.406\"", finding.Evidence);
        Assert.Contains("\"FileHash\"=\"" + Convert.ToBase64String(ProbeFixture.Hash(target)) + "\"", finding.Evidence);
        Assert.Contains("\"Path\"=\"" + fixture.Workers()[0].Replace("\\", "\\\\") + "\"", finding.Evidence);
        // Only the differing worker needs new values.
        Assert.DoesNotContain("AllowList\\" + Path.GetFileName(fixture.Workers()[1]) + "\\Entry]", finding.Evidence);
    }

    private const string V16Whitelist = @"SOFTWARE\Siemens\Automation\Openness\16.0\Whitelist\TiaMcp.PlcWorker.16.exe";

    [Theory]
    [InlineData("Entry", "Entry (1)", false)]
    [InlineData("Entry (1)", "Entry", false)]
    [InlineData("Entry", "Entry (1)", true)]
    public void V16_finds_the_current_worker_alongside_an_older_registration(string first, string second, bool staleUnversioned)
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations = [new() { Version = "16.0.0.0" }];
        string worker = EnvironmentBundleFiles.WorkerExecutable("16");
        var current = fixture.Registered(worker);
        var old = OpennessAllowList.Expected(Path.Combine("old", worker), ProbeFixture.Modified.AddDays(-1), new byte[32]);
        fixture.Sources.AllowListEntry = _ => staleUnversioned ? old : null;
        var queried = UseRegistry(fixture, new()
        {
            [V16Whitelist] = [(first, first == "Entry" ? old : current), (second, second == "Entry" ? old : current)],
        });
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(EnvironmentFindingStatus.Pass, finding.Status);
        Assert.Contains(worker + ": allowed", finding.Evidence);
        Assert.Equal(new[] { OpennessAllowList.RegistryKey + "\\" + worker, V16Whitelist }, queried);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void V16_requires_all_identity_fields_in_one_recognised_entry(bool staleUnversioned)
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations = [new() { Version = "16.0.0.0" }];
        string worker = EnvironmentBundleFiles.WorkerExecutable("16");
        var current = fixture.Registered(worker);
        var wrongHash = new AllowListEntry { Path = current.Path, DateModified = current.DateModified, FileHash = "old hash" };
        var wrongPath = new AllowListEntry { Path = "old path", DateModified = current.DateModified, FileHash = current.FileHash };
        fixture.Sources.AllowListEntry = _ => staleUnversioned ? wrongHash : null;
        UseRegistry(fixture, new()
        {
            [V16Whitelist] = [("Entry", wrongHash), ("Entry (1)", wrongPath), ("Entry (12)", null), ("Backup", current), ("Entry (1) copy", current)],
        });
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(EnvironmentFindingStatus.Fail, finding.Status);
        // The evidence names the root of the entry that decided the difference.
        Assert.Contains(worker + (staleUnversioned ? @": AllowList entry differs (hash)" : @": 16.0\Whitelist entry differs (hash)"), finding.Evidence);
        Assert.Contains("Yes to all", finding.Evidence);
        Assert.Contains("rebuilt or updated worker needs new values", finding.Evidence);
        Assert.DoesNotContain("Windows Registry Editor", finding.Evidence);
    }

    [Fact]
    public void V16_retains_a_matching_unversioned_entry_and_reports_an_unreadable_fallback_as_unknown()
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations = [new() { Version = "16.0.0.0" }];
        fixture.Sources.RegisteredEntries = _ => throw new UnauthorizedAccessException("fixture denied");
        Assert.Equal(EnvironmentFindingStatus.Pass, fixture.Check("openness-allowlist").Status);
        fixture.Sources.AllowListEntry = _ => null;
        Assert.Equal(EnvironmentFindingStatus.Unknown, fixture.Check("openness-allowlist").Status);
    }

    // "Yes to all" across upgrades can leave AllowList\<worker>\Entry (old) next to Entry (N) (current) for any release.
    [Theory]
    [InlineData("21", "Entry", "Entry (1)")]
    [InlineData("21", "Entry (1)", "Entry")]
    [InlineData("15.1", "Entry", "Entry (3)")]
    [InlineData("16", "Entry (2)", "Entry")]
    public void AllowList_finds_the_current_worker_in_a_numbered_entry(string release, string first, string second)
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations = [new() { Version = TiaVersionCatalog.Runnable.Single(v => v.Key == release).ApiVersion }];
        string worker = EnvironmentBundleFiles.WorkerExecutable(release);
        string key = OpennessAllowList.RegistryKey + "\\" + worker;
        var current = fixture.Registered(worker);
        var old = OpennessAllowList.Expected(Path.Combine("old", worker), ProbeFixture.Modified.AddDays(-1), new byte[32]);
        fixture.Sources.AllowListEntry = name => name == worker ? old : null;
        var queried = UseRegistry(fixture, new()
        {
            [key] = [(first, first == "Entry" ? old : current), (second, second == "Entry" ? old : current)],
            [V16Whitelist] = [("Entry", old)],
        });
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(EnvironmentFindingStatus.Pass, finding.Status);
        Assert.Contains(worker + ": allowed", finding.Evidence);
        Assert.Equal(new[] { key }, queried);
    }

    [Theory]
    [InlineData("21")]
    [InlineData("16")]
    public void AllowList_with_only_stale_entries_still_fails(string release)
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations = [new() { Version = TiaVersionCatalog.Runnable.Single(v => v.Key == release).ApiVersion }];
        string worker = EnvironmentBundleFiles.WorkerExecutable(release);
        string key = OpennessAllowList.RegistryKey + "\\" + worker;
        var current = fixture.Registered(worker);
        var wrongPath = new AllowListEntry { Path = "old path", DateModified = current.DateModified, FileHash = current.FileHash };
        var wrongDate = new AllowListEntry { Path = current.Path, DateModified = "2020/01/01 00:00:00.000", FileHash = current.FileHash };
        var wrongHash = new AllowListEntry { Path = current.Path, DateModified = current.DateModified, FileHash = "old hash" };
        fixture.Sources.AllowListEntry = _ => null;
        // Together the three entries hold every current value, but no single entry does.
        var queried = UseRegistry(fixture, new() { [key] = [("Entry", wrongPath), ("Entry (1)", wrongDate), ("Entry (2)", wrongHash)] });
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(EnvironmentFindingStatus.Fail, finding.Status);
        Assert.Contains(worker + ": AllowList entry differs (path)", finding.Evidence);
        Assert.Contains("Yes to all", finding.Evidence);
        Assert.Equal(release == "16" ? new[] { key, V16Whitelist } : new[] { key }, queried);
    }

    [Theory]
    [InlineData("21")]
    [InlineData("16")]
    public void AllowList_ignores_child_keys_that_are_not_numbered_entries(string release)
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations = [new() { Version = TiaVersionCatalog.Runnable.Single(v => v.Key == release).ApiVersion }];
        string worker = EnvironmentBundleFiles.WorkerExecutable(release);
        var current = fixture.Registered(worker);
        (string, AllowListEntry?)[] ignored = [("Entry backup", current), ("Entry (0)", current), ("Entry (01)", current), ("Entry(1)", current),
            ("Entry (1) copy", current), ("Backup", current)];
        fixture.Sources.AllowListEntry = _ => null;
        UseRegistry(fixture, new() { [OpennessAllowList.RegistryKey + "\\" + worker] = ignored, [V16Whitelist] = ignored });
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(EnvironmentFindingStatus.Fail, finding.Status);
        Assert.Contains(worker + (release == "16" ? @": no AllowList or 16.0\Whitelist entry" : ": no AllowList entry"), finding.Evidence);
    }

    // A synthetic read-only registry: application key -> child keys in enumeration order. Returns the enumerated application keys.
    private static List<string> UseRegistry(ProbeFixture fixture, Dictionary<string, (string Child, AllowListEntry? Entry)[]> keys)
    {
        var queried = new List<string>();
        fixture.Sources.RegisteredEntries = key =>
        {
            queried.Add(key);
            return OpennessAllowList.ReadEntries(key, path => keys.TryGetValue(path, out var children) ? children.Select(c => c.Child).ToArray() : [],
                path => keys[path[..path.LastIndexOf('\\')]].Single(c => c.Child == path[(path.LastIndexOf('\\') + 1)..]).Entry);
        };
        return queried;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AllowList_checks_only_the_V21_worker_when_only_V21_is_installed(bool registered)
    {
        var fixture = new ProbeFixture();
        string worker = EnvironmentBundleFiles.WorkerExecutable("21");
        var allowed = fixture.Sources.AllowListEntry;
        var queried = new List<string>();
        var enumerated = UseRegistry(fixture, new());
        fixture.Sources.AllowListEntry = name => { queried.Add(name); return registered && name == worker ? allowed(name) : null; };
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(registered ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, finding.Status);
        Assert.Equal(new[] { worker }, queried);
        // Numbered entries are read only when the single Entry does not match, and never from 16.0\Whitelist for V21.
        Assert.Equal(registered ? [] : new[] { OpennessAllowList.RegistryKey + "\\" + worker }, enumerated);
        Assert.Contains(worker + (registered ? ": allowed" : ": no AllowList entry"), finding.Evidence);
        if (registered) Assert.DoesNotContain("Windows Registry Editor", finding.Evidence);
        else Assert.Contains(@"AllowList\" + worker + @"\Entry]", finding.Evidence);
        var skipped = Assert.Single(finding.Evidence.Split('\n'), line => line.Contains("not installed", StringComparison.OrdinalIgnoreCase));
        foreach (var release in TiaVersionCatalog.Runnable.Where(v => v.Key != "21"))
        {
            Assert.Contains(release.DisplayName, skipped);
            Assert.DoesNotContain(EnvironmentBundleFiles.WorkerExecutable(release.Key), finding.Evidence);
        }
        // V21.1 is a release of its own and is listed as not installed; V21 itself is not.
        Assert.DoesNotMatch(@"V21(?!\.)", skipped);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("error")]
    public void AllowList_explains_why_no_installations_can_be_checked(string report)
    {
        var fixture = new ProbeFixture();
        fixture.Report.Installations.Clear();
        if (report == "null") fixture.Sources.Doctor = () => null;
        if (report == "error") fixture.Sources.Doctor = () => throw new UnauthorizedAccessException("fixture denied");
        var finding = fixture.Check("openness-allowlist");
        Assert.Equal(EnvironmentFindingStatus.Unknown, finding.Status);
        string reason = report == "empty" ? "installation" : report == "error" ? "fixture denied" : "doctor";
        Assert.Contains(reason, finding.Evidence, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".exe", finding.Evidence);
    }

    [Fact]
    public void AllowList_check_never_guesses_without_a_bundle_or_a_registry_view()
    {
        var fixture = new ProbeFixture();
        fixture.Sources.AllowListEntry = null;
        Assert.Equal(EnvironmentFindingStatus.Unknown, fixture.Check("openness-allowlist").Status);
        fixture = new ProbeFixture();
        fixture.Sources.FileExists = _ => false;
        Assert.Equal(EnvironmentFindingStatus.Unknown, fixture.Check("openness-allowlist").Status);
        fixture = new ProbeFixture();
        fixture.Context.BundleRoot = null;
        Assert.Equal(EnvironmentFindingStatus.Unknown, fixture.Check("openness-allowlist").Status);
    }

    [Fact]
    public void Listed_membership_needs_a_new_logon_until_the_token_contains_the_group()
    {
        var fixture = new ProbeFixture();
        fixture.Report.Checks.Single(c => c.Id == "TIA-GROUP").Status = CheckStatus.Fail;
        fixture.Sources.ListedGroupMember = () => true;
        Assert.Equal("NewLogon", fixture.Check("membership").Result);
        fixture.Report.Checks.Single(c => c.Id == "TIA-GROUP").Status = CheckStatus.Pass;
        fixture.Sources.ListedGroupMember = () => throw new InvalidOperationException("must not query member list with a valid token");
        Assert.Equal(EnvironmentFindingStatus.Pass, fixture.Check("membership").Status);
    }

    [Fact]
    public void Guidance_does_not_claim_to_have_attached_and_read_only_fallback_names_actual_locations()
    {
        var fixture = new ProbeFixture();
        fixture.Sources.Doctor = () => throw new InvalidOperationException("no TIA");
        Assert.Equal(EnvironmentFindingStatus.Guidance, fixture.Check("confirmation").Status);
        fixture.Context.UserFallback = true;
        var data = fixture.Check("data");
        Assert.Equal("Fallback", data.Result); Assert.Contains(fixture.Context.DataRoot, data.Evidence);
        Assert.Contains(fixture.Context.ConfigDirectory, data.Evidence); Assert.Contains(fixture.Context.LogsDirectory, data.Evidence);
    }

    // Issue 37: exports move to the user folder; the page says so instead of reporting a writable product folder.
    [Theory, InlineData(true), InlineData(false)]
    public void A_product_folder_without_write_access_for_normal_programs_is_one_finding(bool userFallback)
    {
        var fixture = new ProbeFixture();
        fixture.Context.UserFallback = userFallback;
        fixture.Context.ProtectedFolder = "protected-product-folder"; fixture.Context.OutputRoot = "user-exports";
        var data = fixture.Check("data");
        Assert.Equal((EnvironmentFindingStatus.Guidance, "ProtectedFolder"), (data.Status, data.Result));
        Assert.Contains("protected-product-folder", data.Evidence); Assert.Contains("user-exports", data.Evidence);
        fixture.Sources.Writable = _ => false;
        Assert.Equal(EnvironmentFindingStatus.Fail, fixture.Check("data").Status);
    }

    // WIZ-1: Openness attaches only to a TIA Portal of the same user in the same Windows session.
    [Theory]
    [InlineData("same", EnvironmentFindingStatus.Pass, "Pass")]
    [InlineData("other-user", EnvironmentFindingStatus.Guidance, "OtherUser")]
    [InlineData("other-session", EnvironmentFindingStatus.Guidance, "OtherUser")]
    [InlineData("unreadable-owner", EnvironmentFindingStatus.Unknown, "Unknown")]
    [InlineData("unreadable-session", EnvironmentFindingStatus.Unknown, "Unknown")]
    [InlineData("other-user-beside-unreadable", EnvironmentFindingStatus.Guidance, "OtherUser")]
    [InlineData("denied-current-session", EnvironmentFindingStatus.Unknown, "LikelyElevated")]
    [InlineData("denied-other-session", EnvironmentFindingStatus.Guidance, "OtherUser")]
    [InlineData("none", EnvironmentFindingStatus.Info, "NotRunning")]
    public void TIA_process_user_compares_owner_and_session_with_the_current_user(string scenario, EnvironmentFindingStatus status, string result)
    {
        PortalProcessOwner[] processes = scenario switch
        {
            "same" => [new(10, ProbeFixture.CurrentSid, 1), new(11, ProbeFixture.CurrentSid.ToLowerInvariant(), 1)],
            "other-user" => [new(10, ProbeFixture.CurrentSid, 1), new(11, ProbeFixture.OtherSid, 1)],
            "other-session" => [new(10, ProbeFixture.CurrentSid, 2)],
            "unreadable-owner" => [new(10, null, 1)],
            "unreadable-session" => [new(10, ProbeFixture.CurrentSid, null)],
            "other-user-beside-unreadable" => [new(10, null, 1), new(11, ProbeFixture.OtherSid, 1)],
            "denied-current-session" => [new(10, null, 1, tokenDenied: true)],
            "denied-other-session" => [new(10, null, 2, tokenDenied: true)],
            _ => [],
        };
        var fixture = new ProbeFixture();
        fixture.Sources.PortalOwners = () => new(ProbeFixture.CurrentSid, 1, processes);
        var finding = fixture.Check("tia-process-user");
        Assert.Equal(status, finding.Status);
        Assert.Equal(result, finding.Result);
        Assert.Equal(processes.Length, finding.Evidence.Length == 0 ? 0 : finding.Evidence.Split('\n').Length);
        Assert.All(processes, process => Assert.Contains("PID=" + process.ProcessId + " user=", finding.Evidence));
        // Evidence is shared through diagnostic bundles: relations only, never a SID.
        Assert.DoesNotContain("S-1-5-21", finding.Evidence, StringComparison.OrdinalIgnoreCase);
        string expected = scenario switch
        {
            "same" => "PID=10 user=current user session=current session",
            "other-user" => "PID=11 user=other user session=current session",
            "other-session" => "PID=10 user=current user session=other session",
            "unreadable-owner" => "PID=10 user=unreadable session=current session",
            "unreadable-session" => "PID=10 user=current user session=unreadable",
            "denied-current-session" => "PID=10 user=denied (likely elevated) session=current session",
            "denied-other-session" => "PID=10 user=unreadable session=other session",
            _ => "",
        };
        Assert.Contains(expected, finding.Evidence);
    }

    [Fact]
    public void Doctor_lists_each_TIA_process_relative_to_the_current_user_and_never_reports_a_failed_listing_as_stopped()
    {
        var running = OpennessDoctor.CheckTiaRunning(() => new(ProbeFixture.CurrentSid, 1,
            [new(10, ProbeFixture.CurrentSid, 1), new(11, ProbeFixture.OtherSid, 2), new(12, null, null)]));
        Assert.Equal(CheckStatus.Pass, running.Status);
        Assert.Equal("running, 3 instance(s) - the MCP operator session can attach; PID=10 user=current user session=current session; "
            + "PID=11 user=other user session=other session; PID=12 user=unreadable session=unreadable", running.Detail);
        var stopped = OpennessDoctor.CheckTiaRunning(() => new(ProbeFixture.CurrentSid, 1, []));
        Assert.Equal("not running - start TIA Portal before attaching", stopped.Detail);
        var failed = OpennessDoctor.CheckTiaRunning(() => throw new UnauthorizedAccessException("denied"));
        Assert.Equal(CheckStatus.Warn, failed.Status);
        Assert.Equal("could not be determined: denied", failed.Detail);
    }

    [Fact]
    public void Engine_can_start_for_diagnostics_when_TIA_readiness_fails()
    {
        var fixture = new ProbeFixture();
        fixture.Report.Checks.Single(c => c.Id == "TIA-INSTALL").Status = CheckStatus.Fail;
        fixture.Report.Checks.Single(c => c.Id == "TIA-INSTALL").Detail = "no installation found";
        fixture.Report.Checks.Single(c => c.Id == "TIA-INSTALL").Remedy = "Install TIA Portal with Openness.";
        var finding = fixture.Check("openness-readiness");
        Assert.Equal(EnvironmentFindingStatus.Fail, finding.Status);
        Assert.Equal("NotReady", finding.Result);
        Assert.Contains("MCP engine can start", finding.Evidence);
        Assert.Contains("Install TIA Portal with Openness", finding.Evidence);
    }

    [Theory]
    [InlineData("hostfxr.dll")]
    [InlineData("System.Private.CoreLib.dll")]
    [InlineData("Microsoft.AspNetCore.dll")]
    [InlineData("PresentationFramework.dll")]
    [InlineData("dotnet.exe")]
    public void The_bundled_runtime_requires_each_runtime_component(string missing)
    {
        var fixture = new ProbeFixture();
        fixture.Sources.FileExists = path => Path.GetFileName(path) != missing;
        Assert.Equal(EnvironmentFindingStatus.Fail, fixture.Check("runtime").Status);
    }

    [Fact]
    public void Wrong_runtime_major_missing_root_and_missing_endpoint_do_not_pass()
    {
        var fixture = new ProbeFixture();
        fixture.Sources.Directories = directory => [Path.Combine(directory, "9.0.1")];
        Assert.Equal(EnvironmentFindingStatus.Fail, fixture.Check("runtime").Status);
        fixture.Context.BundleRoot = null;
        Assert.Equal(EnvironmentFindingStatus.Unknown, fixture.Check("engine-21").Status);
        fixture.Context.HttpPrefix = null;
        Assert.Equal("NoEndpoint", fixture.Check("url").Result);
    }

    [Fact]
    public void Port_conflicts_include_pid_and_process_and_foundation_requires_exact_release_worker()
    {
        var fixture = new ProbeFixture();
        fixture.Sources.PortOwners = port => [new("127.0.0.1:" + port, 42, "host port=" + port, null)];
        Assert.Contains("PID=42 host port=8765", fixture.Check("port").Evidence);
        foreach (var key in new[] { "14sp1", "15.1", "16", "17", "18", "19" })
        {
            var required = EnvironmentBundleFiles.Required(fixture.Context.BundleRoot, key).ToArray();
            Assert.Contains(required, p => p.EndsWith(Path.Combine("worker", "TiaMcp.PlcWorker." + key + ".exe")));
            Assert.Contains(required, p => p.EndsWith("TiaMcp.FoundationHost.exe"));
            Assert.All(required, path => Assert.Contains("v" + key, path));
        }
    }

    [Theory]
    [InlineData("TiaMcp.Logic.dll", "engine-21")]
    [InlineData("TiaMcp.Runtime.dll", "engine-20")]
    [InlineData("TiaMcp.WorkerChannel.dll", "engine-14sp1")]
    [InlineData("TiaMcp.Adapters.Contracts.dll", "engine-15.1")]
    [InlineData("TiaMcp.Core.Security.dll", "engine-17")]
    [InlineData("TiaMcp.Core.Protocol.dll", "engine-17")]
    public void An_executable_alone_does_not_pass_when_its_bootstrap_dependencies_are_missing(string missing, string id)
    {
        var fixture = new ProbeFixture(); fixture.Sources.FileExists = path => Path.GetFileName(path) != missing;
        Assert.Equal(EnvironmentFindingStatus.Fail, fixture.Check(id).Status);
        Assert.Contains(missing, fixture.Check(id).Evidence);
    }

    [Theory]
    [InlineData("own", "OwnService")]
    [InlineData("foreign", "PortUsed")]
    [InlineData("mixed", "PortUsed")]
    [InlineData("unavailable", "PortUsed")]
    [InlineData("sibling", "PortUsed")]
    [InlineData("parent", "PortUsed")]
    public void Port_ownership_uses_the_full_path_of_every_listener(string scenario, string expected)
    {
        var fixture = new ProbeFixture();
        string root = fixture.Context.BundleRoot;
        string own = EnvironmentBundleFiles.Host(root.ToUpperInvariant(), "21");
        string foreign = EnvironmentBundleFiles.Host(Path.GetFullPath("other-bundle"), "21");
        string path = scenario switch
        {
            "foreign" => foreign,
            "unavailable" => null,
            "sibling" => EnvironmentBundleFiles.Host(root + "-copy", "21"),
            "parent" => Path.Combine(root, "..", "other-bundle", "host.exe"),
            _ => own,
        };
        var listener = new PortOwner("127.0.0.1:8765", 12, "host", path);
        fixture.Sources.PortOwners = _ => scenario == "mixed" ? [listener, new("[::1]:8765", 34, "second", foreign)] : [listener];
        var finding = fixture.Check("port");
        Assert.Equal(expected, finding.Result);
        Assert.Equal(expected == "OwnService" ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, finding.Status);
        Assert.Contains("127.0.0.1:8765 PID=12 host", finding.Evidence);
        Assert.Contains(path ?? "path unavailable", finding.Evidence);
        if (scenario == "mixed") Assert.Contains("[::1]:8765 PID=34 second", finding.Evidence);
    }

    [Theory]
    [InlineData("alias", "OwnService")]
    [InlineData("sibling", "PortUsed")]
    [InlineData("root unavailable", "PortUsed")]
    [InlineData("owner unavailable", "PortUsed")]
    [InlineData("access denied", "PortUsed")]
    public void Port_ownership_retries_with_the_final_paths_of_both_root_and_owner(string scenario, string expected)
    {
        var fixture = new ProbeFixture();
        const string root = @"S:\Workbench";
        const string image = @"C:\SUITE~1\host.exe";
        fixture.Context.BundleRoot = root;
        fixture.Sources.PortOwners = _ => [new("127.0.0.1:8765", 12, "host", image)];
        var resolved = new List<string>();
        fixture.Sources.ResolveFinalPath = path =>
        {
            resolved.Add(path);
            if (path == root) return scenario == "root unavailable" ? null : @"C:\Suite\Workbench";
            if (path != image) throw new ArgumentException("Unexpected fixture path");
            return scenario switch
            {
                "owner unavailable" => null,
                "access denied" => throw new UnauthorizedAccessException(),
                "sibling" => @"C:\Suite\Workbench-old\host.exe",
                _ => @"C:\SUITE\WORKBENCH\runtime\host.exe",
            };
        };
        var finding = fixture.Check("port");
        Assert.Equal(expected, finding.Result);
        Assert.Contains(root, resolved);
        if (scenario != "root unavailable") Assert.Contains(image, resolved);
        Assert.Contains(image, finding.Evidence);
    }

    [Fact]
    public void Port_ownership_accepts_a_plain_match_without_resolving_any_handles()
    {
        var fixture = new ProbeFixture();
        string image = Path.Combine(fixture.Context.BundleRoot, "runtime", "host.exe");
        fixture.Sources.PortOwners = _ => [new("127.0.0.1:8765", 12, "host", image)];
        int calls = 0;
        fixture.Sources.ResolveFinalPath = _ => { calls++; return null; };
        Assert.Equal("OwnService", fixture.Check("port").Result);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("firewall", "block", EnvironmentFindingStatus.Fail, "Blocked")]
    [InlineData("firewall", "block on an unlisted network", EnvironmentFindingStatus.Unknown, "MaybeBlocked")]
    [InlineData("firewall", "unreadable", EnvironmentFindingStatus.Unknown, "Unknown")]
    [InlineData("firewall", "", EnvironmentFindingStatus.Pass, "Pass")]
    [InlineData("url", "taken", EnvironmentFindingStatus.Fail, "Taken")]
    [InlineData("url", "missing", EnvironmentFindingStatus.Fail, "Fail")]
    public void An_obstacle_beside_the_own_permission_has_its_own_result(string id, string state, EnvironmentFindingStatus status, string result)
    {
        var fixture = new ProbeFixture();
        if (id == "url") { fixture.Sources.UrlReserved = _ => false; fixture.Sources.UrlTaken = _ => state == "taken"; }
        else fixture.Sources.Firewall = (_, _) => (true, state == "unreadable" ? null : state.StartsWith("block", StringComparison.Ordinal) ? "Some rule" : "",
            state == "block");
        var finding = fixture.Check(id);
        Assert.Equal((status, result), (finding.Status, finding.Result));
        if (state.StartsWith("block", StringComparison.Ordinal)) Assert.EndsWith("\nSome rule", finding.Evidence);
    }

    // Only this computer reaches 127.0.0.1: no URL reservation, no firewall rule and no administrator are involved, so nothing is asked.
    [Theory]
    [InlineData("url", "http://127.0.0.1:8765/")]
    [InlineData("firewall", "http://127.0.0.1:8765/")]
    [InlineData("url", "http://[::1]:8765/")]
    [InlineData("firewall", "http://[::1]:8765/")]
    public void A_loopback_service_needs_no_network_permission(string id, string prefix)
    {
        var fixture = new ProbeFixture();
        fixture.Context.HttpPrefix = prefix;
        fixture.Sources.UrlReserved = _ => throw new InvalidOperationException("No reservation is read for a loopback address.");
        fixture.Sources.FirewallAllowed = _ => throw new InvalidOperationException("No firewall rule is read for a loopback address.");
        var finding = fixture.Check(id);
        Assert.Equal((EnvironmentFindingStatus.Info, "Loopback"), (finding.Status, finding.Result));
        Assert.Contains(prefix, finding.Evidence);
    }

    [Theory]
    // A listener on another address of this computer uses the same number without a conflict.
    [InlineData("192.168.1.20:8765", null, "Pass")]
    [InlineData("0.0.0.0:8765", null, "PortUsed")]
    [InlineData("127.0.0.1:8765", null, "PortUsed")]
    [InlineData("192.168.1.20:8765", "127.0.0.1:8765", "OwnService")]
    [InlineData("0.0.0.0:8765", "127.0.0.1:8765", "OwnService")]
    [InlineData("[::1]:8765", "127.0.0.1:8765", "OwnService")]
    [InlineData("[::1]:8765", null, "Pass")]
    public void A_loopback_port_is_judged_by_the_listeners_a_local_client_can_meet(string foreign, string own, string expected)
    {
        var fixture = new ProbeFixture();
        fixture.Context.HttpPrefix = "http://127.0.0.1:8765/";
        var owners = new List<PortOwner> { new(foreign, 34, "nginx", @"C:\nginx\nginx.exe") };
        if (own != null) owners.Add(new(own, 12, "host", EnvironmentBundleFiles.Host(fixture.Context.BundleRoot, "21")));
        fixture.Sources.PortOwners = _ => [.. owners];
        var finding = fixture.Check("port");
        Assert.Equal(expected, finding.Result);
        Assert.Equal(expected == "PortUsed" ? EnvironmentFindingStatus.Fail : EnvironmentFindingStatus.Pass, finding.Status);
    }

    private sealed class ProbeFixture
    {
        public const string CurrentSid = "S-1-5-21-1000-2000-3000-1001";
        public const string OtherSid = "S-1-5-21-1000-2000-3000-500";
        public DoctorReport Report { get; } = new()
        {
            Installations = [new() { Version = "21.0.0.0", EngineeringDllPath = "fake/PublicAPI/net48/Siemens.Engineering.Base.dll" }],
            Checks =
                [new() { Id = "ENV-NETFX", Status = CheckStatus.Pass, Detail = "Release 528040" }, new() {
                    Id = "TIA-GROUP", Status = CheckStatus.Pass, Detail = "token" },
                new() { Id = "TIA-INSTALL", Status = CheckStatus.Pass, Detail = "V21 installed" }],
        };
        public EnvironmentCheckContext Context { get; } = new()
        {
            BundleRoot = Path.GetFullPath("fake-bundle"), DataRoot = Path.GetFullPath("user-data"),
            ConfigDirectory = Path.GetFullPath("actual-config"), LogsDirectory = Path.GetFullPath("actual-logs"),
            // A network address, as in a virtual machine: only there the URL reservation and the firewall count.
            HttpPrefix = "http://192.168.56.10:8765/", RemoteEndpoints = ["http://192.168.56.10:8765/mcp"],
        };
        public EnvironmentProbeSources Sources { get; }
        public ProbeFixture() => Sources = new()
        {
            Doctor = () => Report, ListedGroupMember = () => false, FileExists = _ => true,
            Directories = directory => [Path.Combine(directory, "10.0.12")], Writable = _ => true,
            PortOwners = _ => [], UrlReserved = _ => true, FirewallAllowed = _ => true,
            ProxyConnection = endpoints => new("proxy-remote", EnvironmentFindingStatus.Pass, "Pass", string.Join("\n", endpoints)),
            PortalOwners = () => new(CurrentSid, 1, [new(4242, CurrentSid, 1)]),
            FileIdentity = path => new(Modified, Hash(path)),
            AllowListEntry = Registered,
        };
        // The registration that matches the bundled worker with this file name.
        public AllowListEntry Registered(string name)
        {
            string worker = Workers().Single(w => Path.GetFileName(w) == name);
            return OpennessAllowList.Expected(worker, Modified, Hash(worker));
        }
        public static readonly DateTime Modified = new(2026, 10, 19, 13, 9, 44, 406, DateTimeKind.Utc);
        public static byte[] Hash(string path) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(path)));
        public string[] Workers() => TiaMcp.Versioning.TiaVersionCatalog.Runnable
            .Select(v => Path.GetFullPath(TiaMcp.Core.Protocol.Locations.BundleLayout.WorkerPath(Context.BundleRoot, v.Key)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        public EnvironmentFinding Check(string id) => new WorkbenchEnvironmentChecks(Context, Sources).Run().Single(f => f.Id == id);
    }
}
