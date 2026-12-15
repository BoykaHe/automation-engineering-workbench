using System;
using System.Collections.Generic;
using System.Linq;
using TiaOpenness.Core;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Tests;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class EngineResultTextTests(WpfContext wpf)
{
    public static IEnumerable<object[]> Errors() => V4Fixtures.SupplementalData().Skip(1)
        .Select(e => new object[] { e.GetRawText() });

    [Theory, MemberData(nameof(Errors))]
    public void EveryV4CodeIsLocalizedInBothLanguagesAndInTheCallRow(string json)
    {
        V4Fixtures.RegenerateIfRequested();
        var result = HostToolResult.Read(json);
        string english = "", chinese = "";
        foreach (var language in new[] { AppLanguage.English, AppLanguage.Chinese })
            wpf.RunWithLanguage(language, () =>
            {
                string text = ToolResultText.Error(result);
                Assert.NotEmpty(text); Assert.DoesNotContain("[Engine.", text);
                Assert.NotEqual(result.Error!.Message, text);
                if (language == AppLanguage.English) english = text; else chinese = text;
                var row = new CallRow(new CallRecord("r", DateTimeOffset.UtcNow, "host", "21", "tool", false,
                    CallResult.Failed, 1, "target", "{}", LocalizedText.Empty, result.ErrorCode!,
                    LocalizedText.Literal("Untranslated native detail"), LocalizedText.Empty));
                Assert.Contains(text, row.Error);
            });
        Assert.NotEqual(english, chinese);
        Assert.Contains(chinese, c => c >= '\u4e00' && c <= '\u9fff');
    }

    // The readiness report has its cause only in English. In Chinese the refusal showed the fix alone.
    [Theory]
    [InlineData(null, true, "请安装 TIA Portal V21。", "未找到 TIA Portal 或其 Openness API 文件。请安装 TIA Portal V21。")]
    [InlineData("C:/Portal V21", false, "请注销并重新登录。", "当前用户不在“Siemens TIA Openness”组中。请注销并重新登录。")]
    [InlineData(null, true, "TIA Portal V21.1 使用自己的版本键：请选择 21.1（--release-key 21.1），不要选择 21。",
        "TIA Portal V21.1 使用自己的版本键：请选择 21.1（--release-key 21.1），不要选择 21。")]
    public void RefusalNamesTheCauseAndTheFixInBothLanguages(string? path, bool inGroup, string fixZh, string expected)
    {
        var envelope = new System.Text.Json.Nodes.JsonObject { ["data"] = new System.Text.Json.Nodes.JsonObject {
            ["environment"] = new System.Text.Json.Nodes.JsonObject { ["tiaInstallPath"] = path, ["opennessGroupOk"] = inGroup,
                ["cause"] = "The cause.", ["recommendedFix"] = "The fix.", ["recommendedFixZh"] = fixZh } } };
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Assert.Equal(expected, ToolResultText.Refusal(envelope)));
        wpf.RunWithLanguage(AppLanguage.English, () => Assert.Equal("The cause. The fix.", ToolResultText.Refusal(envelope)));
    }

    [Fact]
    public void CompileErrorsHasFriendlyTextInBothLanguages()
    {
        wpf.RunWithLanguage(AppLanguage.English, () => Assert.Contains("Compilation", ToolResultText.Error("COMPILE_ERRORS")));
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Assert.Contains("编译", ToolResultText.Error("COMPILE_ERRORS")));
    }

    [Theory]
    [InlineData("SESSION_RESET_REQUIRED", "older host", "旧版宿主")]
    public void OlderHostErrorsHaveFriendlyTextInBothLanguages(string code, string english, string chinese)
    {
        wpf.RunWithLanguage(AppLanguage.English, () => Assert.Contains(english, ToolResultText.Error(code)));
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Assert.Contains(chinese, ToolResultText.Error(code)));
    }

    [Theory]
    [InlineData("PARTIAL_FAILURE", "Partial result", "部分结果")]
    [InlineData("OUTCOME_UNKNOWN", "Unknown outcome", "结果未知")]
    public void IncompleteOutcomesNeverDisplayAsSuccess(string code, string english, string chinese)
    {
        var result = V4Fixtures.Supplemental().Select(e => HostToolResult.Read(e.GetRawText())).Single(r => r.ErrorCode == code);
        var text = ToolResultText.Outcome(result);
        Assert.False(result.IsCompleteSuccess);
        wpf.RunWithLanguage(AppLanguage.English, () => Assert.Equal(english, text.Resolve()));
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Assert.Equal(chinese, text.Resolve()));
    }
}
