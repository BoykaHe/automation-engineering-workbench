using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Generation.Planning.Tests;
using TiaMcp.Logic.Exchange;
using TiaMcp.Logic.Generation;
using TiaMcp.Versioning;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Shared;

internal sealed class CatalogExampleFiles(string release, string fixtureRoot, string defaultProject)
{
    internal static readonly string Repository = TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    internal static readonly string BlockXml = Path.Combine(Repository, "tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/SimaticMl/17/MCP_RC_FC.xml");
    private static readonly string Languages = Path.Combine(Repository, "content/reference/tool-examples/languages");
    private static readonly string Tables = Path.Combine(Repository, "tests/Host/TiaMcp.ToolPipeline.Tests/Fixtures/TableExchange");
    private string Tags => Path.Combine(Tables, release == "14sp1" ? "tags-v14sp1.xml" : "tags-v21.xml");
    private string Version => TiaVersionCatalog.Get(release).DisplayName;

    private string? exampleProject;
    internal string BoundProject => exampleProject ?? defaultProject;

    internal void Bind(string tool, JsonObject args, string root)
    {
        exampleProject = null;
        var outputs = ApprovalOutputTargets.Arguments(tool, args).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        BindObject(tool, args, root, outputs);
        BindCommentExports(tool, args, root);
        BindAlarmExports(tool, args, root);
        if (tool == "PatchPlcBlockDocument" && ((string?)args["expectedDocumentHash"])?.StartsWith('<') == true)
        {
            string xml = PlcDocumentEditing.Read((string)args["filePath"]!);
            args["expectedDocumentHash"] = PlcDocumentEditing.Inspect(xml)["documentFingerprint"]!.DeepClone();
        }
        if (tool == "ManagePlcGitRepository") CatalogGitFixture.Create((string)args["repositoryPath"]!);
        if (tool == "BuildPlcSymbolManifestFromPath" && args["files"] is JsonArray files)
        {
            for (int i = 0; i < files.Count; i++)
            {
                var name = (string)files[i]!;
                if (name.StartsWith('<')) files[i] = name = "Tags.xml";
                var path = PathUnder((string)args["inputRoot"]!, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File
                    .WriteAllText(path,
                        $"<Document><Engineering version='{Version}'/><SW.Tags.PlcTagTable><ObjectList><SW.Tags.PlcTag><AttributeList><Name>Ready</Name><DataTypeName>Bool</DataTypeName><LogicalAddress>%M0.0</LogicalAddress></AttributeList></SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable></Document>");
            }
        }
        if (tool == "InstantiatePlcTemplates")
        {
            // Each row names an output file. Its parent is the export directory required by the wrapper.
            foreach (var row in args["rows"]!.AsArray())
            {
                string path = PathUnder((string)args["exportDirectory"]!, (string)row!["fileName"]!);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            }
        }
        if (tool is "ImportPlcBlockDocuments" or "ImportPlcBlocksDocuments")
        {
            var names = args["fileNamesWithoutExtension"] as JsonArray ?? new JsonArray(args["fileNameWithoutExtension"]!.DeepClone());
            for (int i = 0; i < names.Count; i++)
            {
                string name = (string)names[i]!;
                if (name.StartsWith('<'))
                {
                    names[i] = name = "DB_Example";
                    if (args.ContainsKey("fileNameWithoutExtension")) args["fileNameWithoutExtension"] = name;
                }
                string path = PathUnder((string)args["importPath"]!, name + ".s7dcl");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string example = Path.Combine(Languages, Path.GetFileName(path));
                if (File.Exists(example)) File.Copy(example, path, true);
                else File.WriteAllText(path, File.ReadAllText(Path.Combine(Languages, "DB_Example.s7dcl")).Replace("DB_Example", name));
                string resources = Path.ChangeExtension(example, ".s7res");
                if (File.Exists(resources)) File.Copy(resources, Path.ChangeExtension(path, ".s7res"), true);
            }
        }
    }

    private void BindObject(string tool, JsonObject args, string root, HashSet<string> outputs)
    {
        var paths = ApprovalOutputTargets.Normalize(tool, args).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, node) in args.ToArray())
        {
            if (node is JsonObject child)
            {
                string innerTool = key == "arguments" && args["name"] is JsonValue selected && selected.TryGetValue<string>(out var innerName) ? innerName
                    : tool;
                BindObject(innerTool, child, root, ApprovalOutputTargets.Arguments(innerTool, child).Select(p => p.Key).ToHashSet());
                continue;
            }
            if (node is JsonArray list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is JsonObject item) BindObject(tool, item, root, []);
                    else if (list[i] is JsonValue element && element.TryGetValue<string>(out var entry) && Path.IsPathFullyQualified(entry))
                        list[i] = Input(tool, key, root, entry);
                }
                continue;
            }
            if (node is not JsonValue scalar || !scalar.TryGetValue<string>(out var value) || value.Length == 0) continue;
            if (tool == "ConvertEngineeringTable" && (string?)args["kind"] == "dataBlockLayout" && key is "inputPath" or "templatePath")
            {
                string path = PathUnder(root, value, key);
                string source = key == "inputPath" ? "db-v21.xml" : "udt-motortype.xml";
                string target = key == "inputPath" ? path : Path.Combine(path, source);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(Tables, source), target, true);
                args[key] = path;
                continue;
            }
            if (key == "spec" && value.TrimStart().StartsWith('{') && JsonNode.Parse(value) is JsonObject spec)
            {
                BindObject(tool, spec, root, []);
                args[key] = spec.ToJsonString();
                continue;
            }
            if (tool == "ImportPlcWatchTableOffline" && key == "filePath")
            {
                string kind = (string?)args["tableKind"] == "force" ? "Force" : "Watch";
                string path = PathUnder(root, value, kind);
                if (!Path.HasExtension(path)) path += ".xml";
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string table = "SW.WatchAndForceTables.Plc" + kind + "Table";
                new XDocument(new XElement("Document", new XElement("Engineering", new XAttribute("version", Version)),
                    new XElement(table, new XAttribute("ID", "0"), new XElement("AttributeList", new XElement("Name", kind))))).Save(path);
                args[key] = path;
                continue;
            }
            // A master-copy destination selects an object inside the library.
            if (tool == "ManageLibraryMasterCopy" && key == "destinationPath") continue;
            if (key == "expectedProjectFile" || key == "projectIdentity" && Path.IsPathFullyQualified(value))
            {
                if (Path.IsPathFullyQualified(value))
                {
                    string project = Input(tool, key, fixtureRoot, value);
                    exampleProject ??= project;
                    args[key] = project;
                }
                else args[key] = BoundProject;
                continue;
            }
            if (key == "recordPath" && tool == "PublishGenerationRecord")
            {
                string record = PathUnder(fixtureRoot, value);
                Directory.CreateDirectory(Path.GetDirectoryName(record)!);
                args[key] = record;
                continue;
            }
            if (!paths.Contains(key) && !Path.IsPathFullyQualified(value) && key is not ("inputRoot" or "workspaceRoot" or "templateFile")
                && !(tool == "OpenProject" && key == "path")) continue;
            if (outputs.Contains(key) || key is "outputPath" or "destinationDirectory" or "newProjectPath" or "evidenceDirectory" or "logFilePath")
            {
                var bound = PathUnder(root, value, key);
                Directory.CreateDirectory(Path.GetDirectoryName(bound)!);
                args[key] = bound;
            }
            else args[key] = Input(tool, key, root, value);
        }
    }

    private static string PathUnder(string root, string value, string replacement = "input")
    {
        string relative = value[(Path.GetPathRoot(value)?.Length ?? 0)..];
        string[] parts = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or ".." || p.Contains(':'))) throw new InvalidDataException("Unexpected relative fixture path: " + value);
        string path = root;
        foreach (var part in parts)
            path = Path.Combine(path, Regex.Replace(part, "<[^>]*>", replacement));
        return path;
    }

    private string Input(string tool, string key, string root, string value)
    {
        string path = PathUnder(root, value, key);
        bool documents = tool is "ImportPlcBlockDocuments" or "ImportPlcBlocksDocuments" && key == "importPath";
        if (key == "importPath" && !documents && !Path.HasExtension(path)) path += ".xml";
        if (!Path.HasExtension(path) || documents)
        {
            Directory.CreateDirectory(path);
            switch (tool, key)
            {
                case ("AuditEngineeringExports", "directoryPath"):
                case ("ScanPlcSourceAnnotations", "sourceDirectory" or "directory"):
                    File.Copy(BlockXml, Path.Combine(path, "MCP_RC_FC.xml"));
                    File.Copy(Path.Combine(Languages, "FC_Add.scl"), Path.Combine(path, "FC_Add.scl"));
                    break;
                case ("AnalyzePlcReferences", "sourceDirectory" or "directory"):
                    var block = XDocument.Load(BlockXml);
                    block.Descendants("SW.Blocks.FC").Single().Element("AttributeList")!.Element("Name")!.Value = "FB_Pump";
                    block.Save(Path.Combine(path, "FB_Pump.xml"));
                    File
                        .WriteAllText(Path.Combine(path, "Main.xml"),
                            $"<Document><Engineering version='{Version}'/><SW.Blocks.OB ID='0'><AttributeList><Name>Main</Name><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.OB></Document>");
                    break;
                case ("BuildPlcPlantModel", "directory"):
                    File.WriteAllText(Path.Combine(path, "FB_Station1.scl"), """
                        FUNCTION_BLOCK "FB_Station1"
                        VERSION : 0.1
                        VAR
                            Valve : "FB_Valve2Pos";
                        END_VAR
                        BEGIN
                            #Valve(OpenFeedback := "B_Open", ClosedFeedback := "B_Closed", OpenCommand => "Y_Open", CloseCommand => "Y_Close");
                        END_FUNCTION_BLOCK
                        """);
                    break;
                case ("ValidateClassicHmiMinimalPackageFiles" or "ValidateClassicHmiMinimalPackagePlcSync", "path"):
                    TiaMcp.Logic.ModelContextProtocol.ClassicHmiMinimalPackageBuilder.WriteFiles("""
                        {"name":"Fixture","screenDesign":{"screen":{"name":"Overview","width":800,"height":480},
                        "items":[{"type":"Text","name":"StatusText","left":20,"top":20,"width":160,"height":40,"text":"Ready"}]},
                        "tagTable":{"name":"FixtureTags","tags":[{"name":"Ready","dataType":"Bool","length":"1"}]}}
                        """, path);
                    break;
                case ("ManageUnifiedCwcPackage", "sourceDirectory" or "directory"):
                    Directory.CreateDirectory(Path.Combine(path, "control"));
                    File.WriteAllText(Path.Combine(path, "control/index.html"), "<html><body></body></html>");
                    File
                        .WriteAllText(Path.Combine(path, "manifest.json"),
                            """{"mver":"1.0.0","control":{"identity":{"name":"Fixture","version":"1.0.0","displayname":"Fixture","type":"guid://12345678-1234-1234-1234-123456789abc"}}}""");
                    break;
                case ("ExtractComponentLibrary", "sourceDirectory"):
                    foreach (string name in new[] { "FB_Cylinder.scl", "UDT_CylinderCfg.xml", "UDT_CylinderLimits.udt" })
                        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LibraryUnit", name), Path.Combine(path, name));
                    break;
                case ("ValidatePlcDocumentSchemas", "schemaDirectory"):
                    File
                        .WriteAllText(Path.Combine(path, "interface.xsd"),
                            """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="http://www.siemens.com/automation/Openness/SW/Interface/v5"><xs:element name="Sections" type="xs:anyType"/></xs:schema>""");
                    break;
                case ("ManageMachineDescription", "inputPath"):
                    var package = StandardPackageStore.Create().Load("tiamcp.basic", "1.0.0");
                    var machine = File.ReadAllText(Path.Combine(Repository, "content/templates/standards/tiamcp.basic/examples/machine.json"));
                    foreach (var file in MachineCsv.Export(package, machine)) File.WriteAllBytes(Path.Combine(path, file.Key), file.Value);
                    break;
                case ("ImportTechnologyObjectsFromDirectory", "sourceDirectory" or "dir"):
                    WriteXml(tool, Path.Combine(path, "Axis.xml"));
                    break;
                case ("ImportPlcProgramFromDirectory" or "ImportPlcBlocksFromDirectory", "sourceDirectory" or "dir" or "sourceDir"):
                    File
                        .WriteAllText(Path.Combine(path, "Main.xml"),
                            $"<Document><Engineering version='{Version}'/><SW.Blocks.FC ID='0'><AttributeList><Name>Main</Name><Number>1</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>");
                    break;
            }
            return path;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) return path;
        var example = Path.Combine(Languages, Path.GetFileName(path));
        if (File.Exists(example)) File.Copy(example, path);
        else if (tool == "DecodePlcSimaticMl")
        {
            var block = TiaMcp.Logic.ModelContextProtocol.PlcBuilderToolJson.ComposeFcBlock("""
                {"blockName":"FC_Ready","blockNumber":10,"inputs":[],"outputs":[{"name":"Ready","datatype":"Bool"}],
                "structuredText":{"operations":[{"op":"assign","target":"#Ready","literalValue":"TRUE"}]}}
                """);
            File.WriteAllText(path, (string)block["xml"]!);
        }
        else if (key == "templateFile" && tool == "BuildUnifiedHmiTemplateApplyDesign")
            File.WriteAllText(path, """
                {"Screen":{"Name":"Overview","Width":800,"Height":480},"Items":[
                {"Type":"Text","Name":"StatusText","Left":20,"Top":20,"Width":160,"Height":40,"Text":"Ready"}]}
                """);
        else if (key == "offlineReleaseSuiteJsonPath")
            File
                .WriteAllText(path,
                    """{"mode":"tia-mcp-offline-release-validation-suite","ok":true,"offlineOnly":true,"items":[{"name":"fixture","ok":true}]}""");
        else if (Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            File.WriteAllBytes(path, TableFile.WriteXlsx(PlcTagTableExchange.ToTable(XDocument.Load(Tags)), "Tags"));
        else if (key == "sourcePath" && tool is "ManageStandardPackage" or "ValidateStandardPackage")
        {
            var package = new PlanningFixture(release).Package();
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var name in package.FileNames)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(package.ReadFile(name));
            }
        }
        else if (Path.GetExtension(path).Equals(".aml", StringComparison.OrdinalIgnoreCase))
            File.WriteAllText(path, $"""<CAEXFile SchemaVersion="2.15" FileName="{Path.GetFileName(path)}"><InstanceHierarchy Name="Project"/></CAEXFile>""");
        else if (Path.GetExtension(path) == ".zip" || Path.GetExtension(path).StartsWith(".zap", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path).StartsWith(".zal", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            using var entry = archive.CreateEntry("Exports/Block.xml").Open();
            using var block = File.OpenRead(BlockXml);
            block.CopyTo(entry);
        }
        else if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase)) WriteXml(tool, path);
        else if (Path.GetExtension(path).Equals(".awl", StringComparison.OrdinalIgnoreCase))
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Migration", "FB_Valve.awl"), path);
        else if (tool == "ComparePlcBlockWithLibrary" && key == "filePath")
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LibraryCompare", "FB_ValveCopy.scl"), path);
        else if (Path.GetExtension(path) == ".scl") File.Copy(Path.Combine(Languages, "FC_Add.scl"), path);
        else if (tool == "ManageMachineDescription" && key == "inputPath")
            File.Copy(Path.Combine(Repository, "content/templates/standards/tiamcp.basic/examples/machine.json"), path);
        else File.WriteAllText(path, Path.GetExtension(path) == ".json" ? "{}" : "Fixture");
        return path;
    }

    // plcComments reads a directory of exports; fromTable also reads the table made from it, here with one new comment.
    private void BindCommentExports(string tool, JsonObject args, string root)
    {
        if (tool != "ConvertEngineeringTable" || (string?)args["kind"] != "plcComments") return;
        bool reading = (string?)args["direction"] == "fromTable";
        string exports = Path.Combine(root, "comment-exports"), edited = Path.Combine(root, "comments.xlsx");
        Directory.CreateDirectory(exports);
        File.Copy(Path.Combine(Tables, "udt-motortype.xml"), Path.Combine(exports, "udt-motortype.xml"), true);
        args[reading ? "templatePath" : "inputPath"] = exports;
        if (!reading) return;
        var table = PlcCommentExchange.ToTable(exports, release, ["zh-CN"], []);
        table.Rows.First(row => row[2] == "Member")[Array.IndexOf(table.Columns, "Comment[zh-CN]")] = "电机转速";
        File.WriteAllBytes(edited, TableFile.WriteXlsx(table, "PlcComments"));
        args["inputPath"] = edited;
    }

    // hmiDiscreteAlarms reads a directory of exports; fromTable also reads the table made from it, here with one marked signal.
    private static void BindAlarmExports(string tool, JsonObject args, string root)
    {
        if (tool != "ConvertEngineeringTable" || (string?)args["kind"] != HmiAlarmExchange.Kind) return;
        bool reading = (string?)args["direction"] == "fromTable";
        string exports = Path.Combine(root, "alarm-exports"), edited = Path.Combine(root, "alarms.xlsx");
        Directory.CreateDirectory(exports);
        File.Copy(Path.Combine(Tables, "tags-v21.xml"), Path.Combine(exports, "tags-v21.xml"), true);
        args[reading ? "templatePath" : "inputPath"] = exports;
        if (!reading) return;
        var table = HmiAlarmExchange.ToTable(exports, "", ["zh-CN"], []);
        foreach (var (column, value) in new[] { ("Create", "x"), ("TriggerTag", "HMI_Motor"), ("AlarmClass", "Errors") })
            table.Rows[0][Array.IndexOf(table.Columns, column)] = value;
        File.WriteAllBytes(edited, TableFile.WriteXlsx(table, HmiAlarmExchange.Sheet));
        args["inputPath"] = edited;
    }

    private void WriteXml(string tool, string path)
    {
        if (tool == "InstantiatePlcTemplates")
        {
            var block = XDocument.Load(BlockXml);
            block.Descendants("SW.Blocks.FC").Single().Element("AttributeList")!.Element("Name")!.Value = "{{Name}}";
            block.Save(path);
        }
        else if (tool == "ImportHmiConnection")
            File
                .WriteAllText(path,
                    $"<Document><Engineering version='{Version}'/><Hmi.Communication.Connection ID='0'><AttributeList><Name>PLC connection</Name></AttributeList></Hmi.Communication.Connection></Document>");
        else if (tool is "ImportTechnologyObject" or "ImportTechnologyObjectsFromDirectory")
            File
                .WriteAllText(path,
                    $"<Document><Engineering version='{Version}'/><SW.TechnologicalObjects.TechnologicalInstanceDB ID='0'><AttributeList><Name>Axis</Name></AttributeList></SW.TechnologicalObjects.TechnologicalInstanceDB></Document>");
        else if (tool == "ConvertEngineeringTable" || tool.Contains("TagTable", StringComparison.Ordinal)) File.Copy(Tags, path, true);
        else if (tool == "PatchPlcBlockDocument") File.WriteAllText(path, """
            <Document><Engineering version="V17"/><SW.Blocks.GlobalDB ID="0"><AttributeList><Name>MotorDB</Name>
            <ProgrammingLanguage>DB</ProgrammingLanguage><Interface><Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5">
            <Section Name="Static"><Member Name="Motor" Datatype="Struct"><Member Name="Speed" Datatype="Real"/></Member>
            <Member Name="Grp" Datatype="Struct"><Member Name="Inner" Datatype="&quot;Drive&quot;"><Sections><Section Name="None">
            <Member Name="Speed" Datatype="Int"><StartValue>8</StartValue></Member></Section></Sections></Member></Member>
            </Section></Sections></Interface></AttributeList><ObjectList><MultilingualText ID="1" CompositionName="Title"><ObjectList>
            <MultilingualTextItem ID="2" CompositionName="Items"><AttributeList><Culture>en-US</Culture><Text>Old title</Text></AttributeList></MultilingualTextItem>
            <MultilingualTextItem ID="3" CompositionName="Items"><AttributeList><Culture>zh-CN</Culture><Text/></AttributeList></MultilingualTextItem>
            </ObjectList></MultilingualText></ObjectList></SW.Blocks.GlobalDB></Document>
            """);
        else File.Copy(BlockXml, path, true);
    }
}
