using TiaMcp.Logic.V4.Domain;
using TiaMcp.Logic.V4.Inputs;
using ModelContextProtocol.Protocol;
using System.Collections.Generic;
using System.ComponentModel;
using ModelContextProtocol.Server;
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.ToolPipeline.Siemens.Services;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class UnifiedHmiGroupsTools
    {
        private readonly UnifiedHmiGroupsService _service;

        public UnifiedHmiGroupsTools(UnifiedHmiGroupsService service) => _service = service;

        [McpServerTool(Name = "ManageUnifiedHmiGroup"),
                Description("[L2][HMI-Unified][WRITE] Create, rename or deleteEmpty a user folder. family=screens/tags; groupPath is an absolute /Group/Sub " +
                "path with readable segments; escape %, /, backslash and ASCII controls within names; old encoded input accepted; relative and backslash " +
                    "paths are refused. newName is one segment for rename. Default dryRun=true. Missing "
                    +
                "parents created, root/nonempty deletion refused. No save/compile/download. Unified script folders are not exposed by the supported API. " +
                "Current native policy; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ManageUnifiedHmiGroupV4(string softwarePath, [Description("screens | tags. Unified HMI user-folder family.")] string family,
                [Description("Absolute /Group/Subgroup path of the folder to create, rename or delete.")] string groupPath,
                    [Description("create | rename | deleteEmpty. ")] string action, string newName = "", bool dryRun = true)
            => UnifiedHmiContract
                .Run("ManageUnifiedHmiGroup", !dryRun, true, () => ManageUnifiedHmiGroup(softwarePath, family, groupPath, action, newName, dryRun));

        public ResponseMessage ManageUnifiedHmiGroup(string softwarePath, string family, string groupPath, string action, string newName = "", bool dryRun =
                true)
            => _service.ManageUnifiedHmiGroup(softwarePath, family, groupPath, action, newName, dryRun);
    }
}
