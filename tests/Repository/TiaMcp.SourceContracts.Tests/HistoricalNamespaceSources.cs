using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-6B-1/6B-2: product namespaces are TiaMcp.<home>[.<old suffix>] (ARCH-6B §3, N-07). What may keep a historical name, and why:
// the native-call weaver looks up InvocationJournal and NativeCallDiagnostics by full name (D-B0, eng/native-call-weaver is a red line);
// PortalException's full name reaches MCP error text (D-B1, harness goldens); runtime data strings (COMMON §2) are not namespaces.
public sealed class HistoricalNamespaceSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly Regex Namespace = new(@"^[ \t]*namespace[ \t]+([A-Za-z_][\w.]*)[ \t]*([;{]?)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex TypeDeclaration = new(@"\b(?:class|struct|enum|interface|record)\s+([A-Za-z_]\w*)", RegexOptions.CultureInvariant);

    // file -> (historical namespace, the only types it may declare there, reason)
    private static readonly Dictionary<string, (string Namespace, string[] Types, string Reason)> Allowed = new(StringComparer.Ordinal)
    {
        ["src/Openness/Adapters/Diagnostics/InvocationJournal.cs"] = ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant"),
        ["src/Openness/Adapters/Diagnostics/NativeCallDiagnostics.cs"] = ("TiaMcpServer.ModelContextProtocol", ["NativeCallDiagnostics"],
            "D-B0 weaver constant"),
        ["src/Openness/Adapters/Diagnostics/NativeCallDiagnostics.Journal.cs"] =
            ("TiaMcpServer.ModelContextProtocol", ["NativeCallDiagnostics"], "D-B0 weaver constant"),
        ["src/Core/Shared/InvocationJournal.cs"] = ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant"),
        ["src/Host/Pipeline/ModelContextProtocol/InvocationJournal.cs"] =
            ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant"),
        ["src/Host/Pipeline/ModelContextProtocol/Tools/McpServer.SerializedCalls.cs"] =
            ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant (the InvocationJournal part has its own block)"),
        ["src/Openness/Adapters.Contracts/Legacy/PortalException.cs"] =
            ("TiaMcpServer.Siemens", ["PortalException"], "D-B1: the full name is MCP error text (response-bytes-v20/v21.txt)"),
    };

    // Data strings that contain a historical word (ARCH-6-COMMON §2): AppDomain slots, legacy process names, the workbench User-Agent.
    private static readonly string[] DataStrings =
    [
        "\"TiaOpenness.Shared.BundleLayout.v4\"", "\"TiaOpenness.Shared.DataLocations.v1\"", "\"TiaOpenness.Shared.DataLocations.host\"",
        "\"TiaOpenness.Shared.DataLocations.logFailures\"", "{ \"TiaOpenness\", \"TiaMcpServer\", \"TiaMcpConfigurator\" }", "\"TiaMcpConfigurator/\"",
    ];

    private static string[] Sources(params string[] patterns) => patterns.SelectMany(pattern =>
            Directory.EnumerateFiles(Path.Combine(Root, "src"), pattern, SearchOption.AllDirectories))
        .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
        .Where(path => !path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)).Order(StringComparer.Ordinal).ToArray();

    private static bool Historical(string name) => Regex.IsMatch(name, @"\A(?:TiaMcpServer|TiaMcpConfigurator|TiaOpenness\.Shared)(?:\.|\z)");

    // (namespace, top-level type names) of every namespace declaration; nested types are not listed.
    private static List<(string Namespace, List<string> Types)> Blocks(string text)
    {
        text = Regex.Replace(text, @"//[^\n]*", "");
        var blocks = new List<(string, List<string>)>();
        var matches = Namespace.Matches(text).ToArray();
        for (var i = 0; i < matches.Length; i++)
        {
            var start = matches[i].Index + matches[i].Length;
            var end = matches[i].Groups[2].Value == ";" ? text.Length : i + 1 < matches.Length ? matches[i + 1].Index : text.Length;
            var body = text[start..end];
            var open = matches[i].Groups[2].Value == ";" ? -1 : body.IndexOf('{');
            var depth = new int[body.Length + 1];
            for (int p = open + 1, d = 0; p < body.Length; p++)
            {
                depth[p] = d;
                if (body[p] == '{') d++;
                else if (body[p] == '}') d--;
            }
            var close = Enumerable.Range(open + 1, Math.Max(0, body.Length - open - 1)).FirstOrDefault(p => body[p] == '}' && depth[p] == 0, body.Length);
            var types = TypeDeclaration.Matches(body).Where(type => type.Index > open && type.Index < close && depth[type.Index] == 0)
                .Select(type => type.Groups[1].Value).ToList();
            blocks.Add((matches[i].Groups[1].Value, types));
        }
        return blocks;
    }

    [Fact]
    public void Only_the_kept_types_declare_a_historical_namespace()
    {
        var offenders = new List<string>();
        foreach (var file in Sources("*.cs"))
            foreach (var (ns, types) in Blocks(File.ReadAllText(Path.Combine(Root, file))).Where(block => Historical(block.Namespace)))
            {
                if (Allowed.TryGetValue(file, out var allowed) && allowed.Namespace == ns && types.All(allowed.Types.Contains)) continue;
                offenders.Add(file + " declares " + ns + " { " + string.Join(", ", types) + " }");
            }
        Assert.True(offenders.Count == 0, "Historical namespaces outside the keep list:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_kept_files_exist_and_still_declare_their_kept_types()
    {
        foreach (var (file, allowed) in Allowed)
        {
            var path = Path.Combine(Root, file);
            Assert.True(File.Exists(path), file);
            Assert.False(string.IsNullOrWhiteSpace(allowed.Reason), file + " needs a reason");
            var declared = Blocks(File.ReadAllText(path)).Where(block => block.Namespace == allowed.Namespace).SelectMany(block => block.Types).ToArray();
            foreach (var type in allowed.Types) Assert.Contains(type, declared);
            Assert.All(declared, type => Assert.Contains(type, allowed.Types));
        }
    }

    [Fact]
    public void The_weaver_still_names_the_kept_diagnostics_types()
    {
        var weaver = File.ReadAllText(Path.Combine(Root, "eng/native-call-weaver/Weaver.cs"));
        Assert.Contains("\"TiaMcpServer.ModelContextProtocol.NativeCallDiagnostics\"", weaver);
        Assert.Contains("\"TiaMcpServer.ModelContextProtocol.InvocationJournal\"", weaver);
    }

    [Fact]
    public void Portal_failure_text_keeps_the_exception_full_name()
    {
        foreach (var release in new[] { "v20", "v21" })
        {
            var golden = File.ReadAllText(Path.Combine(Root, "tests/Host/TiaMcp.Harness/Golden/response-bytes-" + release + ".txt"));
            Assert.Contains("\"error\":\"TiaMcpServer.Siemens.PortalException: synthetic portal failure\"", golden);
        }
        var source = File.ReadAllText(Path.Combine(Root, "src/Openness/Adapters.Contracts/Legacy/PortalException.cs"));
        Assert.Contains(Blocks(source), block => block.Namespace == "TiaMcpServer.Siemens" && block.Types.SequenceEqual(["PortalException"]));
    }

    // ARCH-6E-3b: test namespaces and test project root namespaces lose the historical names too. Four test stand-ins impersonate the
    // product InvocationJournal, whose full name the weaver pins (D-B0), so they keep TiaMcpServer.ModelContextProtocol.
    private static readonly Dictionary<string, string[]> TestStandIns = new(StringComparer.Ordinal)
    {
        ["tests/Host/TiaMcp.SharedSession.Tests/SessionStubs.cs"] = ["InvocationJournal"],
        ["tests/Openness/TiaMcp.Adapters.Contracts.Tests/WorkerSessionStandIns.cs"] = ["InvocationJournal"],
        ["tests/TestFixtures/TiaMcp.NativeWrites.Fixture/SdScopedImport.cs"] = ["InvocationJournal"],
        ["tests/TestFixtures/TiaMcp.PlcPath.Fixture/CrossReferenceStandIns.cs"] = ["InvocationJournal"],
    };

    private static string[] TestFiles(string pattern) => Directory.EnumerateFiles(Path.Combine(Root, "tests"), pattern, SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
        .Where(path => !path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)).Order(StringComparer.Ordinal).ToArray();

    private static bool HistoricalTestName(string name) =>
        name.Split('.').Any(part => part is "Engine" or "EngineHost" or "KeptCode" or "Studio" or "TiaMcpServer" or "TiaMcpConfigurator");

    [Fact]
    public void Test_namespaces_carry_no_historical_name_except_the_journal_stand_ins()
    {
        var offenders = new List<string>();
        foreach (var file in TestFiles("*.cs"))
            foreach (var (ns, types) in Blocks(File.ReadAllText(Path.Combine(Root, file))).Where(block => HistoricalTestName(block.Namespace)))
            {
                if (TestStandIns.TryGetValue(file, out var allowed) && ns == "TiaMcpServer.ModelContextProtocol" && types.All(allowed.Contains)) continue;
                offenders.Add(file + " declares " + ns + " { " + string.Join(", ", types) + " }");
            }
        Assert.True(offenders.Count == 0, "Historical test namespaces outside the stand-in list:\n" + string.Join("\n", offenders));
        foreach (var (file, types) in TestStandIns)
        {
            Assert.True(File.Exists(Path.Combine(Root, file)), file);
            var text = File.ReadAllText(Path.Combine(Root, file));
            Assert.Contains("namespace TiaMcpServer.ModelContextProtocol", text);
            foreach (var type in types) Assert.Matches(@"\b(?:class|struct)\s+" + type + @"\b", text);
        }
    }

    [Fact]
    public void Test_project_root_namespaces_carry_no_historical_name()
    {
        var offenders = new List<string>();
        foreach (var file in TestFiles("*.csproj").Concat(TestFiles("*.props")).Concat(TestFiles("*.targets")))
            foreach (Match match in Regex.Matches(File.ReadAllText(Path.Combine(Root, file)), @"<RootNamespace>([^<]*)</RootNamespace>"))
                if (HistoricalTestName(match.Groups[1].Value)) offenders.Add(file + ": " + match.Groups[1].Value);
        Assert.True(offenders.Count == 0, "Historical test root namespaces:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Retired_roots_appear_in_product_sources_only_as_data_strings()
    {
        var offenders = new List<string>();
        foreach (var file in Sources("*.cs", "*.xaml", "*.csproj", "*.props", "*.targets"))
        {
            var lines = File.ReadAllLines(Path.Combine(Root, file));
            for (var i = 0; i < lines.Length; i++)
            {
                var line = DataStrings.Aggregate(lines[i], (text, data) => text.Replace(data, "", StringComparison.Ordinal));
                if (Regex.IsMatch(line, @"\bTiaMcpConfigurator\b|\bTiaOpenness\.Shared\b")) offenders.Add(file + ":" + (i + 1) + ": " + lines[i].Trim());
            }
        }
        Assert.True(offenders.Count == 0, "TiaMcpConfigurator / TiaOpenness.Shared outside the listed data strings:\n" + string.Join("\n", offenders));
    }

    // ARCH-6B-2 (Engine/Ported half) and 6B-3 (Studio half): the historical type, file and member names. An identifier that keeps the
    // word is listed with the files that may use it and why. Strings, comments and resource keys are data and are not scanned.
    private static readonly Regex HistoricalIdentifier = new(
        @"\b(?:I?Engine(?:Worker|Reply)\w*|Engine[A-Z]\w*|Ported\w*|I?Studio[A-Z]\w*|\w+(?:For|To)Studio\w*)\b", RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, (string[] Files, string Reason)> KeptIdentifiers = new(StringComparer.Ordinal)
    {
        ["EngineWorker"] = (["src/Core/Logic/CliOptions.cs", "src/Core/Logic/CliOptions.Parse.cs"],
            "CliOptions.EngineWorker is the parsed `--engine-worker` flag; the member keeps the spelling of the CLI option it carries"),
        ["EngineServices"] = (["src/Host/Pipeline/McpServer.Batch.cs", "src/Host/Pipeline/McpServer.Maintenance.cs", "src/Host/Pipeline/ToolDispatchLanes.cs",
                "src/Host/Pipeline/ModelContextProtocol/Tools/McpServer.SerializedCalls.cs"],
            "the frozen offlinefixture oracle (tests/TestFixtures/TiaMcp.Offline.Fixtures/Oracle/EngineServices.cs, oracle-sources.json) declares it; "
            + "the product build compiles these uses out (#if !TOOL_PIPELINE_HOST)"),
        ["EngineRouter"] = (["src/Host/Pipeline/McpServer.ToolBridge.cs"],
            "the frozen offlinefixture oracle (Oracle/Siemens/EngineRouter.cs) declares it; compiled out of the product build (#if !TOOL_PIPELINE_HOST)"),
    };

    // Source text without comments, string and character literals. The code in interpolation holes is code and is kept.
    internal static string Code(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var i = 0;
        Scan(text, ref i, result, false);
        return result.ToString();
    }

    // Copies code to result; in a hole it returns after the closing brace.
    private static void Scan(string text, ref int i, System.Text.StringBuilder result, bool hole)
    {
        var depth = 0;
        while (i < text.Length)
        {
            char c = text[i], next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/') { while (i < text.Length && text[i] != '\n') i++; }
            else if (c == '/' && next == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2; result.Append(' ');
            }
            else if (c is '"' or '@' or '$' && StringStart(text, i)) { SkipString(text, ref i, result); result.Append(' '); }
            else if (c == '\'' && i + 2 < text.Length
                && (text[i + 1] != '\\' ? text[i + 2] == '\'' : text.IndexOf('\'', i + 2) is var close and > 0 && close - i <= 12))
            {
                i = text[i + 1] != '\\' ? i + 3 : text.IndexOf('\'', i + 2) + 1; result.Append(' ');
            }
            else if (hole && c == '}' && depth == 0) { i++; return; }
            else
            {
                if (c == '{') depth++; else if (c == '}') depth--;
                result.Append(c); i++;
            }
        }
    }

    private static bool StringStart(string text, int i)
    {
        var j = i;
        while (j < text.Length && text[j] is '@' or '$') j++;
        return j < text.Length && text[j] == '"';
    }

    // Skips one string literal of any kind starting at its first prefix character; holes are scanned as code into result.
    private static void SkipString(string text, ref int i, System.Text.StringBuilder result)
    {
        int dollars = 0; var verbatim = false;
        for (; text[i] != '"'; i++) { if (text[i] == '$') dollars++; else verbatim = true; }
        var quotes = 0; while (i + quotes < text.Length && text[i + quotes] == '"') quotes++;
        if (quotes >= 3)
        {
            i += quotes;
            while (i < text.Length)
            {
                if (text[i] == '"' && text.AsSpan(i).StartsWith(new string('"', quotes), StringComparison.Ordinal)) { i += quotes; return; }
                var braces = 0; while (dollars > 0 && i + braces < text.Length && text[i + braces] == '{') braces++;
                if (dollars > 0 && braces >= dollars) { i += braces; result.Append(' '); Scan(text, ref i, result, true); }
                else i += Math.Max(1, braces);
            }
            return;
        }
        if (quotes == 2) { i += 2; return; }
        for (i++; i < text.Length; i++)
        {
            char c = text[i];
            if (verbatim && c == '"' && i + 1 < text.Length && text[i + 1] == '"') i++;
            else if (!verbatim && c == '\\') i++;
            else if (c == '"') { i++; return; }
            else if (!verbatim && c == '\n') return;
            else if (dollars > 0 && c == '{' && i + 1 < text.Length && text[i + 1] == '{') i++;
            else if (dollars > 0 && c == '}' && i + 1 < text.Length && text[i + 1] == '}') i++;
            else if (dollars > 0 && c == '{') { i++; result.Append(' '); Scan(text, ref i, result, true); i--; }
        }
    }

    private static IEnumerable<(string File, string Identifier)> HistoricalIdentifiers() =>
        Sources("*.cs").SelectMany(file => HistoricalIdentifier.Matches(Code(File.ReadAllText(Path.Combine(Root, file))))
            .Select(match => (file, match.Value)));

    [Fact]
    public void No_source_identifier_carries_a_retired_Engine_or_Ported_name()
    {
        var offenders = HistoricalIdentifiers().Where(use =>
                !(KeptIdentifiers.TryGetValue(use.Identifier, out var kept) && kept.Files.Contains(use.File)))
            .Select(use => use.File + ": " + use.Identifier).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.True(offenders.Length == 0, "Engine/Ported/Studio identifiers outside the keep list:\n" + string.Join("\n", offenders));
    }

    // Old names the Engine/Ported/Studio patterns cannot catch (the word is in the middle or starts in lower case), plus the headline
    // renames of 6B-2 and 6B-3: none of them may come back as a source identifier.
    private static readonly string[] RetiredNames =
    [
        "PlcFoundationEngine", "UpdaterEngine", "WorkbenchEnginePath", "RequireEngine", "EngineSources", "PortedFamilies",
        "FindRootForStudio", "FindResourceForStudio", "CheckPortedHardwareRetirement", "RefusePortedCapability", "InvokePortedAsync",
        "ValidatePortedInput", "RequireMatchingEngine", "portedMethod", "portedRelease", "portedDescriptor", "portedUsage", "portedParameters",
    ];

    [Fact]
    public void No_retired_name_survives_as_a_source_identifier()
    {
        var offenders = Sources("*.cs").SelectMany(file =>
            {
                var code = Code(File.ReadAllText(Path.Combine(Root, file)));
                return RetiredNames.Where(name => Regex.IsMatch(code, @"\b" + name + @"\b")).Select(name => file + ": " + name);
            }).ToArray();
        Assert.True(offenders.Length == 0, "Retired names in source identifiers:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_kept_Engine_identifiers_are_still_used_where_they_are_listed()
    {
        var uses = HistoricalIdentifiers().ToLookup(use => use.Identifier, use => use.File);
        foreach (var (identifier, kept) in KeptIdentifiers)
        {
            Assert.False(string.IsNullOrWhiteSpace(kept.Reason), identifier + " needs a reason");
            Assert.All(kept.Files, file => Assert.Contains(file, uses[identifier]));
        }
    }

    [Fact]
    public void No_source_file_is_named_after_a_retired_Engine_or_Ported_name()
    {
        var offenders = Sources("*").Where(file => Regex.IsMatch(Path.GetFileName(file), @"\A(?:I?Engine(?:Worker|Reply)|Engine[A-Z]|Ported|I?Studio[A-Z])"))
            .ToArray();
        Assert.True(offenders.Length == 0, "Files named after retired Engine/Ported/Studio names:\n" + string.Join("\n", offenders));
    }

    // The adapter facades are *Operations classes; their partial parts are named after the class, never after the retired Worker layer.
    [Fact]
    public void No_adapter_Worker_file_holds_an_Operations_partial()
    {
        var offenders = Sources("*Worker*.cs").Where(file => file.StartsWith("src/Openness/Adapters/Native/", StringComparison.Ordinal)
            && Regex.IsMatch(Code(File.ReadAllText(Path.Combine(Root, file))), @"partial\s+class\s+\w+Operations")).ToArray();
        Assert.True(offenders.Length == 0, "Worker-named files that hold an Operations partial:\n" + string.Join("\n", offenders));
    }

    // 6B-3: the Studio contracts folder and namespace are Portal; no product namespace or folder is named Studio.
    [Fact]
    public void No_product_namespace_or_contracts_folder_is_named_Studio()
    {
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Openness/Adapters.Contracts/Studio")));
        Assert.True(Directory.Exists(Path.Combine(Root, "src/Openness/Adapters.Contracts/Portal")));
        var offenders = Sources("*.cs").Where(file => Regex.IsMatch(Code(File.ReadAllText(Path.Combine(Root, file))),
            @"(?m)^\s*namespace\s+[\w.]*Studio")).ToArray();
        Assert.True(offenders.Length == 0, "Namespaces named Studio:\n" + string.Join("\n", offenders));
    }

    [Theory]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs", "ToolHostPipeline")]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs", "HostConfiguration")]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs", "HostSessionContext")]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs", "IHostWorker")]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs", "IHostWorkerProgress")]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs", "HostWorkerReply")]
    [InlineData("src/Host/FoundationHost/FamilyToolContract.cs", "FamilyToolContract")]
    [InlineData("src/Host/FoundationHost/FamilyToolContract.cs", "FamilyServices")]
    [InlineData("src/Host/Pipeline/FamilyToolDeclarations.cs", "FamilyToolDeclarations")]
    [InlineData("src/Openness/Adapters.Contracts/Releases/ReleaseToolFamilies.cs", "ReleaseToolFamilies")]
    [InlineData("eng/common/TiaMcp.BuildCommon/ReleaseToolFamilies.cs", "ReleaseToolFamilies")]
    [InlineData("eng/common/TiaMcp.BuildCommon/AdapterSourceList.cs", "AdapterSourceList")]
    [InlineData("src/Host/FoundationHost/SharedReleaseHost.cs", "SharedReleaseHost")]
    [InlineData("src/Workbench/Core/HostToolResult.cs", "HostToolResult")]
    [InlineData("src/Workbench/App/Localization/ToolResultText.cs", "ToolResultText")]
    [InlineData("src/Openness/Adapters/Native/Session/AdapterRoot.cs", "AdapterRoot")]
    [InlineData("src/Openness/Adapters/Native/Hmi/HmiOperations.Classic.cs", "HmiOperations")]
    [InlineData("src/Openness/Adapters/Native/Vci/VersionControlOperations.cs", "VersionControlOperations")]
    [InlineData("src/Openness/Adapters/Native/Collaboration/VersionControlOperations.Teamcenter.cs", "VersionControlOperations")]
    public void The_renamed_files_declare_the_types_they_are_named_after(string file, string type)
    {
        var source = Code(File.ReadAllText(Path.Combine(Root, file)));
        Assert.Matches(@"\b(?:class|record|interface|struct)\s+" + type + @"\b", source);
    }

    [Theory]
    [InlineData("src/Host/FoundationHost/TestVisibility.cs")]
    [InlineData("src/Core/Logic/HostVisibility.cs")]
    public void The_visibility_files_keep_their_InternalsVisibleTo_lists(string file) =>
        Assert.Contains("InternalsVisibleTo", File.ReadAllText(Path.Combine(Root, file)), StringComparison.Ordinal);

    [Theory]
    [InlineData("var a = $\"{(x ? \"a\" : \"b\")}\"; EngineKept();", "EngineKept")]
    [InlineData("var a = $@\"{(x ? \"\"a\"\" : 'b')} EngineText\"; EngineKept();", "EngineKept")]
    [InlineData("var a = $\"\"\"raw EngineText \" quote {x} \"\"\"; EngineKept();", "EngineKept")]
    [InlineData("var a = $$\"\"\"raw {x} {{y}} EngineText\"\"\"; EngineKept();", "EngineKept")]
    [InlineData("var a = $\"{{EngineText}} {{{x}}}\"; EngineKept();", "EngineKept")]
    [InlineData("var a = @\"EngineText \"\" more\"; // EngineText\nEngineKept();", "EngineKept")]
    public void The_tokenizer_drops_literals_and_keeps_code(string snippet, string kept)
    {
        var code = Code(snippet);
        Assert.DoesNotContain("EngineText", code, StringComparison.Ordinal);
        Assert.Contains(kept, code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var a = $\"{EngineFoo(1)}\";")]
    [InlineData("var a = $\"x {(c ? \"s\" : EngineFoo)} y\";")]
    [InlineData("var a = $$\"\"\"x {{EngineFoo}} y\"\"\";")]
    [InlineData("var a = $@\"x {EngineFoo} y\";")]
    public void The_tokenizer_keeps_the_code_in_interpolation_holes(string snippet) =>
        Assert.Matches(@"\bEngineFoo\b", Code(snippet));
}
