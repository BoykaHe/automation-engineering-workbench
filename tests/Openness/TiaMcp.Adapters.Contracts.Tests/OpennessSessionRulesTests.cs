using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

// P8-81c (API audit 2026-10-19, F2/F4/F17): explicit refusal codes, UMAC wording and the confirmation-refusal policy.
public sealed class OpennessSessionRulesTests
{
    private const string Secret = "Umac-Secret-7f3!";

    public static IEnumerable<object[]> Codes => new[] { OpennessRefusals.AccessDenied, OpennessRefusals.MissingProducts,
        OpennessRefusals.LicenseNotFound, OpennessRefusals.MultiuserRefused, OpennessRefusals.UmacCredentialsRequired }.Select(c => new object[] { c });

    [Theory]
    [MemberData(nameof(Codes))]
    public void Every_documented_refusal_is_an_explicit_non_poisoning_precondition(string code)
    {
        var native = new InvalidOperationException("native text\r\nsecond line");
        var refusal = OpennessRefusals.Exception(code, "attach", false, native);
        Assert.Equal(code, refusal.Condition);
        Assert.False(refusal.IsArgument);
        Assert.Null(refusal.ParamName);
        Assert.Same(native, refusal.InnerException);
        Assert.Contains("nothing was changed and this session stays usable", refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith("TIA: native text second line", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("may hold files written before the refusal", OpennessRefusals.Message(code, "retrieve", false, null), StringComparison.Ordinal);
    }

    [Fact]
    public void Access_denied_names_the_firewall_steps_and_for_open_the_missing_umac_credentials()
    {
        string attach = OpennessRefusals.Message(OpennessRefusals.AccessDenied, "attach", false, null);
        Assert.Contains("HKLM\\SOFTWARE\\Siemens\\Automation\\Openness\\AllowList", attach, StringComparison.Ordinal);
        Assert.Contains("Yes to all", attach, StringComparison.Ordinal);
        Assert.DoesNotContain("umacUserName", attach, StringComparison.Ordinal);
        string open = OpennessRefusals.Message(OpennessRefusals.AccessDenied, "open", false, null);
        Assert.Contains("pass umacUserName and umacPassword", open, StringComparison.Ordinal);
        Assert.Contains("never logged or echoed", open, StringComparison.Ordinal);
        Assert.Contains("Check umacUserName, umacPassword and umacUserType", OpennessRefusals.Message(OpennessRefusals.AccessDenied, "retrieve", true, null), StringComparison.Ordinal);
        Assert.Contains("missing", OpennessRefusals.Message(OpennessRefusals.ProjectNotVisible, "bind", false, null), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => OpennessRefusals.Message("guessed-code", "attach", false, null));
    }

    [Fact]
    public void A_required_new_project_version_says_that_nothing_was_saved_and_how_to_go_on()
    {
        string save = OpennessRefusals.Message(OpennessRefusals.ProjectVersionRequired, "save", false, "native text");
        Assert.Contains("never upgrades", save, StringComparison.Ordinal);
        Assert.Contains("in TIA Portal yourself", save, StringComparison.Ordinal);
        Assert.EndsWith("Nothing was saved; unsaved changes stay open and this session stays usable. TIA: native text", save, StringComparison.Ordinal);
    }

    // V21.1 added Save(ProjectSaveMode) and ValidateAndRepair(mode, ProjectSaveMode): reflection must not reach the upgrade either.
    [Theory]
    [InlineData("Siemens.Engineering.Project", "Save", 1, true)]
    [InlineData("Siemens.Engineering.Library.UserGlobalLibrary", "save", 1, true)]
    [InlineData("Siemens.Engineering.ValidateAndRepairService", "ValidateAndRepair", 2, true)]
    [InlineData("Siemens.Engineering.Project", "Save", 0, false)]
    [InlineData("Siemens.Engineering.Library.UserGlobalLibrary", "Save", 0, false)]
    public void Reflection_refuses_the_upgrading_save(string type, string method, int arguments, bool refused)
        => Assert
            .Equal(refused, OpennessReflectionPolicy.GuardedWriteRefusal(type, method, arguments)?.Contains("new version", StringComparison.Ordinal) == true);

    // ADR 0060 D4: V21.1 has no CFC, DCC or TestSuite module; their services are refused before any lookup.
    [Theory]
    [InlineData("ChartProvider", "CFC")]
    [InlineData("FunctionCharts.ChartProviderS7", "CFC")]
    [InlineData("Siemens.Engineering.MC.Drives.Dcc.DriveControlChartContainer", "DCC")]
    [InlineData("Siemens.Engineering.MC.Drives.Dcc.DcbLibrary", "DCC")]
    [InlineData("TestSuiteService", "TestSuite")]
    [InlineData("PlcChecksumProvider", null)]
    [InlineData("Provider", null)]
    [InlineData("", null)]
    public void Services_of_absent_products_are_unavailable_on_21_1_only(string service, string? product)
    {
        Assert.Equal(new[] { "CFC", "DCC", "TestSuite" }, OpennessReflectionPolicy.AbsentModules("21.1"));
        foreach (string release in ReleaseRange.All)
        {
            var reply = OpennessReflectionReply.RefuseUnavailableService(release, new OpennessReflectionRequest {
                Operation = "InvokeService", ServiceTypeSuffix = service });
            if (release != "21.1")
            {
                Assert.Empty(OpennessReflectionPolicy.AbsentModules(release));
                Assert.Equal(OpennessReflectionPolicy.SivarcServiceProblem(release, service), reply?.Failure?.Message);
            }
            else if (product == null) Assert.Null(reply);
            else
            {
                Assert.Equal("NotSupportedOnVersion", reply!.Failure!.Code);
                Assert.Contains("no " + product + " module", reply.Failure.Message, StringComparison.Ordinal);
                Assert.False(reply.MayHaveChanged);
            }
        }
    }

    [Fact]
    public void Native_text_is_bounded()
    {
        var message = OpennessRefusals.Message(OpennessRefusals.MissingProducts, "open", false, new string('x', 5000));
        Assert.EndsWith(new string('x', 600) + " ...", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Umac_validation_never_echoes_the_password()
    {
        EngineeringCredentialRules.ValidateUmacCredentials("", "", "");
        EngineeringCredentialRules.ValidateUmacCredentials("engineer", Secret, "Global");
        foreach (var refused in new Action[] {
            () => EngineeringCredentialRules.ValidateUmacCredentials("", Secret, ""),
            () => EngineeringCredentialRules.ValidateUmacCredentials("engineer", Secret, "Local"),
            () => EngineeringCredentialRules.ValidateUmacCredentials("", "", "Project") })
            Assert.DoesNotContain(Secret, Assert.ThrowsAny<ArgumentException>(refused).Message, StringComparison.Ordinal);
        foreach (string code in Codes.Select(c => (string)c[0]))
            Assert.DoesNotContain(Secret, OpennessRefusals.Message(code, "open", true, "TIA refused"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "Yes", "No", "Cancel" }, "Cancel")]
    [InlineData(new[] { "Ok", "Cancel" }, "Cancel")]
    [InlineData(new[] { "Abort", "Retry", "Ignore" }, "Abort")]
    [InlineData(new[] { "Yes", "No" }, "No")]
    [InlineData(new[] { "YesToAll", "NoToAll" }, "NoToAll")]
    [InlineData(new[] { "Ok" }, null)]
    [InlineData(new[] { "Yes", "YesToAll" }, null)]
    public void Confirmation_handler_refuses_by_default_and_never_accepts(string[] offered, string? expected)
    {
        Assert.Equal(expected, PortalDialogPolicy.RefusingChoice(offered));
        Assert.DoesNotContain(PortalDialogPolicy.RefusingChoice(offered), new[] { "Yes", "YesToAll", "Ok", "Retry", "Ignore" });
    }

    [Fact]
    public void Dialog_records_are_bounded_and_copied()
    {
        var records = new List<Dictionary<string, object?>>();
        for (int index = 0; index < PortalDialogPolicy.Capacity + 5; index++)
            PortalDialogPolicy.Record(records, new Dictionary<string, object?> { ["text"] = "dialog " + index });
        var snapshot = PortalDialogPolicy.Snapshot(records);
        Assert.Equal(PortalDialogPolicy.Capacity, snapshot.Length);
        Assert.Equal("dialog 5", snapshot[0]["text"]);
        snapshot[0]["text"] = "changed";
        Assert.Equal("dialog 5", records[0]["text"]);
    }
}
