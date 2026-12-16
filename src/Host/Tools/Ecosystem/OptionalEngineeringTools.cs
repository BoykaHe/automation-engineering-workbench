using System;
using System.Collections.Generic;
using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Logic.Siemens;
using TiaMcp.ToolPipeline.Siemens;
using TiaMcp.ToolPipeline.Siemens.Services;
namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class OptionalEngineeringTools
    {
        private readonly OptionalEngineeringService _optionalEngineering;

        public OptionalEngineeringTools(OptionalEngineeringService optionalEngineering) => _optionalEngineering = optionalEngineering;

        [McpServerTool(Name="ListSivarcRules"),
                Description("[L2][HMI][READ] Exact SiVArc rule category and property-only path; live scalar pagination with schema, complex values excluded. " +
                "Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval. " +
                    "No generation.")]
        public CallToolResult ListSivarcRules([Description("SiVArc rule family: screens | tags | advancedTags (V20+) | alarms | copies | " +
            "textLists.")] string category,
            [Description("Property steps from the SiVArc root for category. Use name to select a collection member, or [] to read the category root.")]
            PropertyStep[] objectPath = null!,
            int offset=0, int limit=100)
        {
            if (Array.IndexOf(SivarcLogic.Categories, category) < 0)
                return McpServer.V4TargetReject("ListSivarcRules", new Error("Select a declared SiVArc rule category.",
                    new InvalidArgumentDetails("category", SivarcLogic.Categories)), true);
            return OptionalPackageContract.Run("ListSivarcRules", false, () =>
            {
                string path = V4Json.Serialize(objectPath ?? Array.Empty<PropertyStep>());
                EngineeringObjectPath.Parse(path);
                return _optionalEngineering.ReadSiVArcRules(category, path, offset, limit);
            }, offset, limit);
        }
        [McpServerTool(Name="ManageSivarcRule"),
                Description("[L2][HMI][WRITE] Native SiVArc rule/folder/table composition create/update/delete with exact collection path and name. Nonempty " +
                "container deletion refused. Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change " +
                    "Workbench write approval. Default "
                    +
                    "preview; no "
                    +
                "generation/save/compile/download.")]
        public CallToolResult ManageSivarcRule(
            [Description("SiVArc rule family: screens | tags | advancedTags (V20+) | alarms | copies | textLists.")] string category,
            [Description("Exact property/name steps to the rule collection; index selection is not supported.")] PropertyStep[] collectionPath,
            [Description("Exact rule, folder or table name at the given path.")] string name,
            [Description("create | update | delete. ")] string action,
            [Description("Writable scalar fields from the ListSivarcRules property schema for the rule, folder or table to create or update.")]
            AttributeMap<Scalar> properties = null!,
            bool dryRun=true)
            => OptionalPackageContract.Run("ManageSivarcRule", !dryRun, () =>
            {
                string path, changes;
                try
                {
                    path = V4Json.Serialize(collectionPath);
                    EngineeringObjectPath.Parse(path);
                    changes = V4Json.Serialize(properties ?? new AttributeMap<Scalar>(new Dictionary<string, Scalar>()));
                }
                catch (Exception error)
                {
                    error.Data["foundationKnownNoMutation"] = true;
                    throw;
                }
                return _optionalEngineering.ManageSiVArcRule(category, path, name, action, changes, dryRun);
            });
    }
}
