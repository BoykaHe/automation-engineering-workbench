using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace TiaMcp.FoundationHost.DeviceAdd.Tests;

// Issue #30 on device creation: a refused exact selection names the rows already read whose article number matches apart from
// spaces or catalog 'x' positions. None of them is selected or created.
public sealed class DeviceCatalogWildcardTests
{
    private const string Pm240 = "OrderNumber:6SL3210-1PE21-1ULx/-";

    [Fact]
    public void Refusal_lists_the_wildcard_row_and_not_the_decoys()
    {
        var rows = new[]
        {
            Row("6SL3210-1PE21-8ULx", "-"),
            Row("6SL3210-1PE21-1ULx", "-"),
            Row("6SL3210-1PE22-7ULx", "-"),
        };
        var (error, creates) = Refuse("6SL3210-1PE21-1UL0", "-", rows);

        Assert.StartsWith(DeviceCreationRules.NoCatalogRow, error.Message, StringComparison.Ordinal);
        Assert.Contains("Catalog entries whose article number matches (catalog 'x' = any letter or digit): " + Pm240 + "; pass one of these "
            + "TypeIdentifiers with version empty.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("8ULx", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("7ULx", error.Message, StringComparison.Ordinal);
        Assert.Equal("preferredMlfb/preferredVersion", error.ParamName);
        Assert.Equal(0, creates);
    }

    [Fact]
    public void Refusal_lists_the_spaced_row_for_a_spaceless_number()
    {
        var (error, creates) = Refuse("6ES7211-1BE40-0XB0", "V4.7", [Row("6ES7 211-1BE40-0XB0", "V4.7")]);

        Assert.StartsWith(DeviceCreationRules.NoCatalogRow, error.Message, StringComparison.Ordinal);
        Assert.Contains("OrderNumber:6ES7 211-1BE40-0XB0/V4.7", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, creates);
    }

    [Fact]
    public void Refusal_without_a_matching_row_keeps_the_plain_sentence()
    {
        var (error, _) = Refuse("6ES7 513-9XX99-0XX0", "V9.9", [Row("6ES7 211-1BE40-0XB0", "V4.7")]);
        Assert.Equal(DeviceCreationRules.NoCatalogRow, error.Message);
    }

    [Fact]
    public void A_full_type_identifier_gets_no_wildcard_candidates()
    {
        var (error, _) = Refuse("OrderNumber:6SL3210-1PE21-1UL0/-", "", [Row("6SL3210-1PE21-1ULx", "-")]);
        Assert.Equal(DeviceCreationRules.NoCatalogRow, error.Message);
    }

    // The catalog stand-in answers like a text search: the caller's exact spaceless text finds nothing, a token finds the rows that
    // contain it. The refusal then runs the native token search (read-only) and lists the rows; nothing is created.
    [Theory]
    [InlineData("6ES7211-1BE40-0XB0", "V4.7", "OrderNumber:6ES7 211-1BE40-0XB0/V4.7")]
    [InlineData("6SL3210-1PE21-1UL0", "-", Pm240)]
    public void Foundation_refusal_runs_the_token_search_for_candidates_the_exact_find_misses(string mlfb, string version, string expected)
    {
        var engine = new AdapterRoot { ReleaseKey = "21" };
        var catalog = engine.AttachedPortal.HardwareCatalog;
        catalog.Rows.AddRange(new[] { Row("6ES7 211-1BE40-0XB0", "V4.7"), Row("6SL3210-1PE21-1ULx", "-"), Row("6SL3210-1PE21-8ULx", "-") });
        catalog.Matches = (filter, row) => row.ArticleNumber!.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var error = Assert.Throws<AdapterPreconditionException>(() => engine.HardwareDevice.AddDeviceWithFallback(mlfb, version, "PLC_2"));

        Assert.StartsWith(DeviceCreationRules.NoCatalogRow + " Catalog entries whose article number matches", error.Message, StringComparison.Ordinal);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("8ULx", error.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { mlfb }.Concat(DeviceCreationRules.WildcardSearchFilters(mlfb)), catalog.Filters);
        Assert.Equal(0, engine.BoundProject.Devices.Calls);
    }

    [Fact]
    public void Token_search_filters_follow_the_native_search()
        => Assert.Equal(new[] { "6ES7211-1BE40-0XB0", "6ES7211", "1BE40", "0XB0" }, DeviceCreationRules.WildcardSearchFilters("6ES7 211-1BE40-0XB0"));

    private static PlcHardwareCatalogCandidate Row(string article, string version)
        => new() { ArticleNumber = article, Version = version, TypeIdentifier = "OrderNumber:" + article + "/" + version };

    private static (AdapterPreconditionException Error, int Creates) Refuse(string mlfb, string version, PlcHardwareCatalogCandidate[] rows)
    {
        var request = new PlcDeviceAddRequest
        {
            Release = "21", Project = @"C:\Test\Test.ap21", RootIdentity = "root", ProcessId = 42,
            PreferredMlfb = mlfb, PreferredVersion = version, Name = "PLC_2",
        };
        int creates = 0;
        var error = Assert.Throws<AdapterPreconditionException>(() => PlcDeviceAddPolicy.Run(request, () => rows, () => [], () => { },
            (_, _) => { creates++; return new PlcDeviceAddItem(); }));
        return (error, creates);
    }
}
