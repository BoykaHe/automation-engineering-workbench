using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.V4.Domain;
using TiaMcp.Logic.V4.Inputs;
using System.ComponentModel;
using ModelContextProtocol.Server;
using TiaMcp.ToolPipeline.Siemens.Services;
namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class MotionProDiagClassicHmiTools
    {
        private readonly MotionProDiagClassicHmiService _motionProDiagClassicHmi;

        public MotionProDiagClassicHmiTools(MotionProDiagClassicHmiService service) => _motionProDiagClassicHmi = service;

        [McpServerTool(Name="ListClassicHmiScripts"),
                Description("[L2][HMI-Classic][READ] Classic (non-Unified) WinCC VB scripts under an exact script folder path: folder tree, script names and " +
                "every readable attribute advertised by the object. Script source is not a typed Openness property; export it with ManageClassicHmiScript. " +
                "Live pagination; Unified targets are refused.")]
        public CallToolResult ListClassicHmiScripts(string softwarePath,[Description("VB script folder to start at ('' = root).")] string folderPath="",
                int offset=0,int limit=100)
            => ClassicMotionToolContract.Invoke("ListClassicHmiScripts", true, false,
                () => _motionProDiagClassicHmi.ReadClassicHmiScripts(softwarePath,folderPath,offset,limit));
        [McpServerTool(Name="ManageClassicHmiScript"),
                Description("[L2][HMI-Classic][WRITE] Exact classic VB script or folder: read, export (new XML file, hashed), import (scriptPath=target " +
                "folder; Override needs confirmDelete=true), delete (confirmDelete=true), createFolder/deleteFolder (empty only), setAttributes (advertised " +
                "writable attributes, readback verified). No Create-from-code exists natively; new scripts come from XML import. Default preview; no " +
                "save/compile/download. Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change " +
                    "Workbench write approval.")]
        public CallToolResult ManageClassicHmiScript(
            string softwarePath,
            [Description("scriptPath: 'Folder/Script' path of the script.")] string scriptPath,
            [Description("read | export | import | delete | createFolder | deleteFolder | setAttributes. ")] string action,
            string filePath="",
            [Description("import only: None (default) refuses existing objects | Override replaces them and needs confirmDelete=true.")] string importOptions=
                "None",
            [Description("Writable attributes of the VB script at scriptPath, keyed by the attribute names advertised by read.")]
            AttributeMap<Scalar> attributes = null!,
            [Description("Required with dryRun=false for delete and for import with Override; keep false until the user agreed.")] bool confirmDelete=false,
            bool dryRun=true,
            [Description("exportOptions: None | WithDefaults (default) | WithReadOnly.")] string exportOptions = "WithDefaults")
            => ClassicMotionToolContract.Invoke("ManageClassicHmiScript", dryRun, action,
                () => _motionProDiagClassicHmi
                    .ManageClassicHmiScript(softwarePath,scriptPath,action,filePath,importOptions,ClassicMotionToolContract.Json(attributes),confirmDelete,
                        dryRun,exportOptions));
        [McpServerTool(Name="ManageClassicHmiCycle"),
                Description("[L2][HMI-Classic][WRITE] Classic HMI cycles: read (all or exact cycleName with advertised time/unit attributes), export (new " +
                "XML file), import (Override needs confirmDelete=true), delete (confirmDelete=true; system cycles refused), setAttributes (readback " +
                "verified). CycleComposition has no native Create. Default preview; no save/compile/download. Native behaviorPolicy=current; " +
                "real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ManageClassicHmiCycle(
            string softwarePath,
            [Description("read | export | import | delete | setAttributes. ")] string action,
            [Description("Exact cycle to read, export or change; read without it returns all cycles.")] string cycleName="",
            string filePath="",
            [Description("import only: None (default) refuses existing objects | Override replaces them and needs confirmDelete=true.")] string importOptions=
                "None",
            [Description("New scalar values keyed by the writable attributes advertised when reading the named cycle.")]
            AttributeMap<Scalar> attributes = null!,
            int offset=0,
            int limit=100,
            [Description("Required with dryRun=false for delete and for import with Override; keep false until the user agreed.")] bool confirmDelete=false,
            bool dryRun=true,
            [Description("exportOptions: None | WithDefaults (default) | WithReadOnly.")] string exportOptions = "WithDefaults")
            => ClassicMotionToolContract.Invoke("ManageClassicHmiCycle", dryRun, action,
                () => _motionProDiagClassicHmi
                    .ManageClassicHmiCycle(softwarePath,action,cycleName,filePath,importOptions,ClassicMotionToolContract.Json(attributes),offset,limit,
                        confirmDelete,dryRun,exportOptions));
        [McpServerTool(Name="ManageClassicHmiTextGraphicList"),
                Description("[L2][HMI-Classic][WRITE] Classic HMI text/graphic lists (listKind text/graphic): read (all or exact listName with advertised " +
                "compositions), readEntries/createEntry/deleteEntry through an advertised compositionName (typeName from GetCreationInfos), export, import " +
                "(Override needs confirmDelete=true), delete (confirmDelete=true), setAttributes. No native list Create; new lists arrive by XML import. " +
                "Default preview; no save/compile/download. Native behaviorPolicy=current; " +
                    "real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ManageClassicHmiTextGraphicList(
            string softwarePath,
            [Description("listKind: text | graphic.")] string listKind,
            [Description("read | readEntries | createEntry | deleteEntry | export | import | delete | setAttributes. ")] string action,
            [Description("Exact list to read, export or change; read without it returns all lists.")] string listName="",
            [Description("compositionName: exact name of the composition (collection) on the object.")] string compositionName="",
            [Description("entryName: exact name of the entry inside the composition.")] string entryName="",
            [Description("typeName: exact type name of the entry to create.")] string typeName="",
            string filePath="",
            [Description("import only: None (default) refuses existing objects | Override replaces them and needs confirmDelete=true.")] string importOptions=
                "None",
            [Description("List attributes for setAttributes, or initial attributes of the entry type named by typeName for createEntry.")]
            AttributeMap<Scalar> attributes = null!,
            int offset=0,
            int limit=100,
            [Description("Required with dryRun=false for delete and for import with Override; keep false until the user agreed.")] bool confirmDelete=false,
            bool dryRun=true,
            [Description("exportOptions: None | WithDefaults (default) | WithReadOnly.")] string exportOptions = "WithDefaults")
            => ClassicMotionToolContract
                .Invoke("ManageClassicHmiTextGraphicList", dryRun, action,
                () => _motionProDiagClassicHmi
                    .ManageClassicHmiTextGraphicList(softwarePath,listKind,action,listName,compositionName,entryName,typeName,filePath,importOptions,
                        ClassicMotionToolContract.Json(attributes),offset,limit,confirmDelete,dryRun,exportOptions));
        [McpServerTool(Name="GetClassicHmiGlobalization"),
                Description("[L2][HMI-Classic][READ] Project multilingual graphics via project.Graphics (V14 SP1-V20) or project GraphicsProvider (V21): " +
                "names, scalar properties and advertised attributes with live pagination. softwarePath is retained for compatibility; no classic device is " +
                "required. Image bytes are not read.")]
        public CallToolResult GetClassicHmiGlobalization([Description("Kept for compatibility; graphics belong to the project, so this selects " +
            "nothing.")] string softwarePath,
                int offset=0,int limit=100)
            => ClassicMotionToolContract.Invoke("GetClassicHmiGlobalization", true, false,
                () => _motionProDiagClassicHmi.ReadClassicHmiGlobalization(softwarePath,offset,limit));
        [McpServerTool(Name="ListClassicHmiFaceplates"),
                Description("[L2][HMI-Classic][READ] Classic HMI faceplate (or vbScript/cScript/all) library types with versions from the project library or " +
                "an exact open global library, under an exact type folder path. Scalar properties only; live pagination; no instantiation.")]
        public CallToolResult ListClassicHmiFaceplates(
            [Description("kind: faceplate | vbScript | cScript | all.")] string kind="faceplate",
            string libraryName="",
            [Description("Folder under the library's Types to start at ('' = root).")] string folderPath="",
            int offset=0,
            int limit=100)
            => ClassicMotionToolContract.Invoke("ListClassicHmiFaceplates", true, false,
                () => _motionProDiagClassicHmi.ReadClassicHmiFaceplates(kind,libraryName,folderPath,offset,limit));


    }
}
