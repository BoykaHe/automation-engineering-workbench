using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Tests.Shared;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.Offline.Tests;

public sealed class HmiTemplateOfflineQaTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "tia_hmi_offline_qa_" + Guid.NewGuid().ToString("N"));
    private static string RepositoryRoot => TestPaths.RepositoryRoot(AppContext.BaseDirectory);

    public HmiTemplateOfflineQaTests() => Directory.CreateDirectory(directory);

    [Fact]
    public void Classic_screen_and_package_require_a_manual_start_screen_check_before_compilation()
    {
        const string design = """
            {"screen":{"name":"RT_Overview","width":800,"height":480,"culture":"en-US"},
             "items":[{"type":"Text","name":"StatusText","left":20,"top":20,"width":160,"height":40,"text":"Ready"}]}
            """;
        string spec = $$$"""
            {"name":"Line","screenDesign":{{{design}}},
             "tagTable":{"name":"MotorTags","tags":[{"name":"Ready","dataType":"Bool","length":"1","connection":"HMI_Connection_1","plcTag":"DB.Status"}]}}
            """;
        var screen = ClassicHmiScreenXmlBuilder.BuildFromJson(design);
        var package = ClassicHmiMinimalPackageBuilder.BuildFromJson(spec);
        var written = ClassicHmiMinimalPackageBuilder.WriteFiles(spec, directory);
        var manifest = JsonNode.Parse(File.ReadAllText((string)written["manifestPath"]!))!;
        var files = ClassicHmiMinimalPackageBuilder.ValidateFiles(directory);
        var sync = ClassicHmiMinimalPackageBuilder.ValidateFilesWithPlcSymbols(directory, """["DB.Status"]""");
        foreach (var report in new[] { screen, package, written, manifest, files, sync })
            Assert.True((bool?)report["ok"], report.ToJsonString());
        Assert.DoesNotContain("StartScreen", (string)screen["xml"]!);
        Assert.Equal((string)screen["xml"]!, File.ReadAllText((string)written["screenXmlPath"]!));
        foreach (var step in new[] { screen["safetyPolicy"]!["apply"], package["safetyPolicy"]!["apply"],
            package["readiness"]!["recommendedNextAction"], manifest["readiness"]!["recommendedNextAction"],
            files["nextValidation"], sync["nextValidation"] })
        {
            Assert.Contains("Runtime settings", (string?)step);
            Assert.Contains("start screen", (string?)step);
            Assert.Contains("before compiling", (string?)step);
        }
        Assert.Contains("Runtime settings", (string?)manifest["importOrder"]?[1]);
        Assert.Contains("Runtime settings", (string?)manifest["nextValidation"]?[1]);
    }

    [Fact]
    public void Classic_offline_report_includes_the_start_screen_step_before_temporary_project_compilation()
    {
        var report = ClassicHmiOfflineValidationSuite.Run(directory);
        Assert.True((bool?)report["ok"], report.ToJsonString());
        string markdown = File.ReadAllText((string)report["markdownPath"]!);
        Assert.Contains("Runtime settings", markdown);
        Assert.Contains("Screen import does not configure the Classic HMI start screen. After importing the first screen, " +
            "select the intended start screen manually in TIA Portal Runtime settings before compiling.", markdown);
    }

    [Fact]
    public void Classic_package_validation_uses_English_for_policy_and_next_steps()
    {
        Write("Line_manifest.json", """{"packageName":"Line","files":[]}""");
        var result = ClassicHmiMinimalPackageBuilder.ValidateFilesWithPlcSymbols(directory, """["DB.Status"]""");
        foreach (var validation in new[] { result, ClassicHmiMinimalPackageBuilder.ValidateFiles(directory) })
            foreach (var field in new[] { "safetyPolicy", "nextValidation" })
                Assert.DoesNotMatch(@"[\p{IsCJKUnifiedIdeographs}]", validation[field]!.ToString());
    }

    [Fact]
    public void Dashboard_conversion_preserves_background_and_title_font()
    {
        var file = Path.Combine(RepositoryRoot, "content/templates/standards/tiamcp.basic/sources/hmi/unified_basic_dashboard_1024x768.json");
        var design = HmiTemplateDesignJsonBuilder.BuildApplyDesign(file, 800, 480);
        Assert.Equal("0xFFF4F7FB", (string?)design["screen"]?["BackColor"]);
        var title = design["items"]!.AsArray().Single(row => (string?)row!["name"] == "Title");
        Assert.Equal(23, (int?)title!["font"]?["Size"]);
    }

    [Fact]
    public void Apply_design_text_culture_is_the_chosen_template_key_or_omitted()
    {
        var root = JsonNode.Parse("""
            {"items":[
              {"name":"Plain","type":"Text","text":"Ready"},
              {"name":"English","type":"Text","text":{"en-US":"Start"}},
              {"name":"Both","type":"Text","text":{"zh-CN":"启动","en-US":"Start"}},
              {"name":"Neutral","type":"Text","text":{"zh":"停止","en-US":"Stop"}}]}
            """)!.AsObject();
        var items = HmiTemplateDesignJsonBuilder.BuildApplyDesign(root, 800, 480)["items"]!.AsArray()
            .ToDictionary(row => (string)row!["name"]!, row => row!.AsObject());
        Assert.Equal("Ready", (string?)items["Plain"]["text"]);
        Assert.False(items["Plain"].ContainsKey("culture"));
        Assert.Equal("Start", (string?)items["English"]["text"]);
        Assert.Equal("en-US", (string?)items["English"]["culture"]);
        Assert.Equal("启动", (string?)items["Both"]["text"]);
        Assert.Equal("zh-CN", (string?)items["Both"]["culture"]);
        Assert.Equal("停止", (string?)items["Neutral"]["text"]);
        Assert.Equal("zh-CN", (string?)items["Neutral"]["culture"]);
    }

    [Fact]
    public void Template_reference_exposes_required_bindings_and_a_missing_reference_package()
    {
        Write("screen.json", """{"screen":{"name":"Overview"},"items":[{"Name":"Lamp","binding":{"plcSymbol":"DB.Ready","direction":"read"}}]}""");
        var result = HmiTemplateReferenceAnalyzer.Analyze(directory, "", directory);
        Assert.False((bool)result["referenceHints"]!["globalLibraryExists"]!);
        Assert.Equal(1, (int)result["templates"]![0]!["requiredTagCount"]!);
    }

    [Fact]
    public void Native_dynamizations_and_template_bindings_use_boolean_read_only_flags()
    {
        Write("screen.json", """{"Screen":{"Name":"Panel"},"Items":[{"Name":"Lamp","Dynamizations":{"Color":{"Tag":"Ready","ReadOnly":"true"}}}]}""");
        var row = HmiTemplateReferenceAnalyzer.Analyze(directory, "", "")["templates"]![0]!["dynamizations"]![0]!;
        Assert.True(row["readOnly"]!.GetValue<bool>());
    }

    [Fact]
    public void Reference_analysis_counts_shipped_screens_and_plc_bindings()
    {
        var folder = Path.Combine(RepositoryRoot, "content/templates/standards/tiamcp.basic/sources/hmi");
        var result = HmiTemplateReferenceAnalyzer.Analyze(folder, "", "");
        var screens = result["templates"]!.AsArray().Select(t => t!.AsObject()).ToDictionary(t => Path.GetFileNameWithoutExtension((string)t["file"]!));
        Assert.Equal(12, screens.Count);
        Assert.DoesNotContain("unified-alarm-classes", screens.Keys);
        Assert.All(screens.Values, t => Assert.True((int)t["itemCount"]! > 0 && (bool)t["templatesFound"]!));
        Assert.Equal(29, screens.Values.Sum(t => (int)t["dynamizationCount"]!));
        void CheckScreen(string key, int items, int bindings, string screen)
        {
            Assert.Equal(items, (int)screens[key]["itemCount"]!);
            Assert.Equal(bindings, (int)screens[key]["dynamizationCount"]!);
            Assert.Equal(screen, (string?)screens[key]["screenName"]);
        }
        CheckScreen("analog.in", 7, 5, "{{device.hmi.screen}}");
        CheckScreen("unit", 12, 10, "{{device.hmi.screen}}");
        CheckScreen("unified_overview_1280x800", 48, 0, "Basic_overview_1280x800");
        Assert.Contains(screens["analog.in"]["dynamizations"]!.AsArray(), row =>
            (string?)row!["tag"] == "{{naming.idb(device)}}.Hmi.Status.Basic.Active" && (bool)row["readOnly"]!);
        Assert.Contains(screens.Values.SelectMany(t => t["dynamizations"]!.AsArray()), row => !(bool)row!["readOnly"]!);
    }

    [Fact]
    public void Reference_analysis_reports_an_empty_screen_and_excludes_non_screen_json()
    {
        Write("empty.json", """{"Screen":{"Name":"Empty"},"Items":[]}""");
        Write("alarms.json", """{"alarmClasses":[]}""");
        var report = HmiTemplateReferenceAnalyzer.Analyze(directory, "", "");
        var empty = Assert.Single(report["templates"]!.AsArray())!;
        Assert.Equal("Empty", (string?)empty["screenName"]);
        Assert.False((bool)empty["templatesFound"]!);
        Assert.False((bool)report["ok"]!);
    }

    [Theory]
    [InlineData("templates/hmi")]
    [InlineData("templates/standards/tiamcp.basic/sources/hmi")]
    public void Shipped_unified_templates_pass_layout_qa(string relativeDirectory)
    {
        var report = HmiTemplateLayoutAnalyzer.AnalyzeDirectory(
            BundleLayout.ResolvePath(RepositoryRoot, relativeDirectory), HmiTemplateLayoutAnalyzer.ExecutionJsonBuilds);
        Assert.True(report["ok"]!.GetValue<bool>(), report.ToJsonString());
        Assert.Equal(7, report["templateCount"]!.GetValue<int>());
        Assert.Equal(0, report["failed"]!.GetValue<int>());
        Assert.All(report["results"]!.AsArray(), row =>
        {
            var size = Regex.Match(Path.GetFileNameWithoutExtension(row!["file"]!.ToString()), @"_(\d{3,5})x(\d{3,5})$");
            Assert.True(size.Success);
            Assert.Equal(int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture), row["width"]!.GetValue<int>());
            Assert.Equal(int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture), row["height"]!.GetValue<int>());
            Assert.True(row["executionJsonChecked"]!.GetValue<bool>());
        });
    }

    [Theory]
    [InlineData("unified_declared_1024x768.json", "{\"Screen\":{\"Width\":1280,\"Height\":720}}", 1280, 720)]
    [InlineData("unified_lowercase_1024x768.json", "{\"screen\":{\"width\":1280,\"height\":720}}", 1280, 720)]
    [InlineData("unified_named_1024x768.json", "{\"screen\":{}}", 1024, 768)]
    [InlineData("unified_plain.json", "{\"screen\":{}}", 800, 480)]
    public void Size_comes_from_the_declaration_then_the_name_then_the_fallback(string name, string json, int width, int height)
    {
        var file = Write(name, json);
        var root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal((width, height), HmiTemplateLayoutAnalyzer.ScreenSize(root, file, 800, 480));
        var layout = HmiTemplateLayoutAnalyzer.AnalyzeFile(file, HmiTemplateLayoutAnalyzer.ExecutionJsonBuilds, 800, 480);
        var design = HmiTemplateDesignJsonBuilder.BuildApplyDesign(file, 800, 480);
        Assert.Equal(width, design["width"]!.GetValue<int>());
        Assert.Equal(height, design["height"]!.GetValue<int>());
        Assert.Equal(width, layout["width"]!.GetValue<int>());
        Assert.Equal(height, layout["height"]!.GetValue<int>());
        Assert.Equal("pass", layout["status"]!.ToString());
    }

    [Fact]
    public void Template_with_no_size_anywhere_still_fails()
    {
        var file = Write("unified_plain.json", "{\"screen\":{},\"items\":[]}");
        var row = HmiTemplateLayoutAnalyzer.AnalyzeFile(file, HmiTemplateLayoutAnalyzer.ExecutionJsonBuilds);
        Assert.Equal("fail", row["status"]!.ToString());
        Assert.Contains(row["errors"]!.AsArray(), error => error!.ToString().StartsWith("invalid-size", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_design_size_matches_the_layout_check()
    {
        var file = Path.Combine(directory, "unified_control_strip_1024x768.json");
        File.Copy(Path.Combine(RepositoryRoot, "content/templates/hmi/unified_control_strip_1024x768.json"), file);
        var design = HmiTemplateDesignJsonBuilder.BuildApplyDesign(file, 800, 480);
        var layout = HmiTemplateLayoutAnalyzer.AnalyzeFile(file, HmiTemplateLayoutAnalyzer.ExecutionJsonBuilds, 800, 480);
        Assert.Equal(1024, design["width"]!.GetValue<int>());
        Assert.Equal(768, design["height"]!.GetValue<int>());
        Assert.Equal(design["width"]!.ToString(), layout["width"]!.ToString());
        Assert.Equal(design["height"]!.ToString(), layout["height"]!.ToString());
        Assert.Equal("pass", layout["status"]!.ToString());
    }

    [Fact]
    public void Precheck_names_why_it_is_not_ok()
    {
        var templates = Path.Combine(directory, "templates");
        Directory.CreateDirectory(templates);
        var xml = Write("empty.xml", """
            <Document><Engineering version="V21"/><SW.Tags.PlcTagTable ID="0">
            <AttributeList><Name>Empty</Name></AttributeList></SW.Tags.PlcTagTable></Document>
            """);
        var report = HmiTemplatePlcSyncPrecheckSuite.Run(templates, xml, Path.Combine(directory, "reports"));
        Assert.False(report["ok"]!.GetValue<bool>());
        var reasons = report["blockingReasons"]!.AsArray();
        var reason = Assert.Single(reasons)!.ToString();
        Assert.StartsWith("no-plc-symbols: " + xml, reason, StringComparison.Ordinal);
        Assert.Contains("no-plc-symbols-found", reason, StringComparison.Ordinal);
        Assert.True(report["selfTest"]!["ok"]!.GetValue<bool>());
    }

    [Fact]
    public void Template_without_required_tags_is_not_ready()
    {
        Write("unified_plain.json", "{\"screen\":{\"BackColor\":\"0xFF000000\"},\"items\":[]}");
        var report = RunPrecheck();
        var template = Assert.Single(report["templates"]!.AsArray())!;
        Assert.True(report["ok"]!.GetValue<bool>());
        Assert.Equal("no-bindings", template["status"]!.ToString());
        Assert.Equal("no-bindings-to-check", template["gate"]!.ToString());
        Assert.False(string.IsNullOrWhiteSpace(template["note"]!.ToString()));
        Assert.Equal(0, report["readyTemplateCount"]!.GetValue<int>());
        Assert.Equal(1, report["noBindingTemplateCount"]!.GetValue<int>());
        Assert.Empty(report["blockingReasons"]!.AsArray());
    }

    [Fact]
    public void Precheck_reports_a_missing_template_directory_and_manifest_errors()
    {
        var missingTemplates = Path.Combine(directory, "missing-templates");
        var missingXml = Path.Combine(directory, "missing.xml");
        var report = HmiTemplatePlcSyncPrecheckSuite.Run(missingTemplates, missingXml, Path.Combine(directory, "reports"));
        Assert.False(report["ok"]!.GetValue<bool>());
        Assert.Contains(report["blockingReasons"]!.AsArray(), reason =>
            reason!.ToString() == "template-directory-missing: " + missingTemplates);
        Assert.Contains(report["blockingReasons"]!.AsArray(), reason =>
            reason!.ToString().StartsWith("no-plc-symbols: " + missingXml, StringComparison.Ordinal)
                && reason.ToString().Contains("xml-file-not-found", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_action_tags_still_block_a_template_without_declared_bindings()
    {
        var templates = JsonNode.Parse("""
            [{"templateName":"Motor","requiredTags":[],"missingRequiredTagsForActions":["Motor_Start"]}]
            """)!.AsArray();
        var result = HmiTemplatePlcSyncPrecheckSuite.BuildPrecheck(templates, new JsonObject());
        var template = Assert.Single(result)!;
        Assert.Equal("blocked", template["status"]!.ToString());
        Assert.Equal("do-not-apply", template["gate"]!.ToString());
    }

    [Theory]
    [InlineData("Motor_Run", "ready")]
    [InlineData("Motor_Missing", "blocked")]
    public void Template_with_a_required_tag_is_still_checked(string symbol, string expectedStatus)
    {
        Write("unified_motor.json", $$"""
            {"TemplateName":"Motor","RequiredTags":[{"Name":"Motor_Run","DataType":"Bool","PlcTag":"{{symbol}}"}],"Items":[]}
            """);
        var report = RunPrecheck();
        var template = Assert.Single(report["templates"]!.AsArray())!;
        Assert.Equal(expectedStatus, template["status"]!.ToString());
        Assert.Equal(expectedStatus, Assert.Single(template["bindingChecks"]!.AsArray())!["status"]!.ToString());
        Assert.Equal(expectedStatus == "ready" ? 1 : 0, report["readyTemplateCount"]!.GetValue<int>());
        Assert.Equal(expectedStatus == "blocked" ? 1 : 0, report["blockedTemplateCount"]!.GetValue<int>());
        Assert.True(report["selfTest"]!["ok"]!.GetValue<bool>());
    }

    private JsonObject RunPrecheck()
    {
        var xml = Write("tags.xml", """
            <Document><Engineering version="V21"/><SW.Tags.PlcTagTable ID="0">
              <AttributeList><Name>MotorTags</Name></AttributeList><ObjectList>
                <SW.Tags.PlcTag ID="1" CompositionName="Tags"><AttributeList>
                  <DataTypeName>Bool</DataTypeName><LogicalAddress>%M0.0</LogicalAddress><Name>Motor_Run</Name>
                </AttributeList></SW.Tags.PlcTag>
              </ObjectList>
            </SW.Tags.PlcTagTable></Document>
            """);
        return HmiTemplatePlcSyncPrecheckSuite.Run(directory, xml, Path.Combine(directory, "reports"));
    }

    private string Write(string name, string content)
    {
        var file = Path.Combine(directory, name);
        File.WriteAllText(file, content);
        return file;
    }

    public void Dispose() => Directory.Delete(directory, true);
}
