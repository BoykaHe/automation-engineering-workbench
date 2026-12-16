using TiaMcp.Logic.V4.Domain;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using ModelContextProtocol.Protocol;
using System.Collections.Generic;
using System.ComponentModel;
using ModelContextProtocol.Server;
using TiaMcp.ToolPipeline.Siemens.Services;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class UnifiedUiModelTools
    {
        private readonly UnifiedUiModelService _service;

        public UnifiedUiModelTools(UnifiedUiModelService service) => _service = service;

        [McpServerTool(Name="GetUnifiedObjectEvents"),
                Description("[L2][HMI-Unified][READ] Enumerate every EventHandlers and PropertyEventHandlers entry (event type, property name, raw script " +
                "fields) of one exact Unified screen or screen item addressed by object JSON path [{property:Screens,name:X},{property:ScreenItems,name:Y}]. " +
                "Also lists the event types the native composition can create. Live offset/limit pagination; no script execution, SyntaxCheck or write.")]
        public CallToolResult ReadUnifiedObjectEventsV4(string softwarePath,
            [Description("Property steps from Unified software to the event owner, for example Screens and then ScreenItems, each with an exact name.")]
            PropertyStep[] objectPath,
            int offset=0,int limit=100)
            => UnifiedHmiContract
                .Run("GetUnifiedObjectEvents", false, false, () => ReadUnifiedObjectEvents(softwarePath, V4Json.Serialize(objectPath), offset, limit), offset,
                    limit);

        public ResponseMessage ReadUnifiedObjectEvents(string softwarePath,string objectPathJson,int offset=0,int limit=100)
            => _service.ReadUnifiedObjectEvents(softwarePath,objectPathJson,offset,limit);

        [McpServerTool(Name="ManageUnifiedObjectParts"),
                Description("[L2][HMI-Unified][WRITE] UI.Parts sub-objects (trend areas, trends, axes, thresholds, columns, selection items, help lines, " +
                "scaling entries, pressed-state tags...) of one exact object path. read without collectionProperty lists collections; read with exact " +
                "collectionProperty lists parts with partIndex. create uses the native Create(string)/Create() of that composition (partName only for named " +
                "parts; columns/thresholds have no Create). update writes public scalar/Color (#AARRGGBB) properties via properties; delete needs exact " +
                "partName or partIndex plus confirmDelete=true. Default preview; readback verified; no save/compile/download. Current native policy; " +
                "real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ManageUnifiedObjectPartsV4(
            string softwarePath,
            [Description("Property steps from Unified software to the owner of collectionProperty, using name to select a screen or item.")]
            PropertyStep[] objectPath,
            [Description("action: the operation to perform - read | create | update | delete.")] string action="read",
            [Description("collectionProperty: name of the collection property that holds the parts.")] string collectionProperty="",
            [Description("Name of a named part; use partIndex for unnamed ones.")] string partName="",
            [Description("partIndex: 0-based index of the part (-1 = by name).")] int partIndex=-1,
            [Description("create only: expected element type of the collection, e.g. HmiTrendAreaPart; empty skips the check.")] string partKind="",
            [Description("Writable fields of the part selected in collectionProperty, keyed by property name. Supply colors as #AARRGGBB.")]
            AttributeMap<Scalar>? properties = null,
            bool confirmDelete=false,
            bool dryRun=true)
            => UnifiedHmiContract
                .Run("ManageUnifiedObjectParts", !dryRun && !WriteStages.IsReadAction("ManageUnifiedObjectParts", action), true, () =>
                    ManageUnifiedObjectParts(softwarePath, V4Json.Serialize(objectPath), action, collectionProperty, partName, partIndex, partKind, V4Json
                        .Serialize(properties ?? new AttributeMap<Scalar>(new Dictionary<string, Scalar>())), confirmDelete, dryRun));

        public ResponseMessage ManageUnifiedObjectParts(string softwarePath,
            string objectPathJson,
            string action="read",
            string collectionProperty="",
            string partName="",
            int partIndex=-1,
            string partKind="",
            string propertiesJson="{}",
            bool confirmDelete=false,
            bool dryRun=true)
            => _service
                .ManageUnifiedObjectParts(softwarePath,objectPathJson,action,collectionProperty,partName,partIndex,partKind,propertiesJson,confirmDelete,
                    dryRun);

        [McpServerTool(Name="ManageUnifiedDynamization"),
                Description("[L2][HMI-Unified][WRITE] Read/create/update/delete the dynamization of one exact property (propertyName) on an exact Unified " +
                "screen/item object path. dynamizationKind Tag/Script/ResourceList/Flashing/Expression/TagParameter maps to native Create<T>(propertyName). " +
                "properties contains exact scalar property names and values, with colors as #AARRGGBB. mappingEntries appends " +
                "[{kind:Simple|Range|Bitmask,properties:{...}}] entries. delete needs confirmDelete=true. Default preview; readback verified; tag/formula " +
                "semantics not validated; no save/compile/download. Current native policy; real-machine verification status: see behaviorCapabilities; this " +
                    "does not change Workbench write approval.")]
        public CallToolResult ManageUnifiedDynamizationV4(
            string softwarePath,
            [Description("Property steps from Unified software to the screen or item that owns propertyName, using name to select collection members.")]
            PropertyStep[] objectPath,
            string propertyName,
            [Description("action: the operation to perform - read | create | update | delete.")] string action="read",
            [Description("create only: Tag | Script | ResourceList | Flashing | Expression (V20+) | TagParameter (V20+).")] string dynamizationKind="",
            [Description("Writable scalar fields on the selected dynamization, keyed by native property name. Supply colors as #AARRGGBB.")]
            AttributeMap<Scalar>? properties = null,
            [Description("mappingEntries: JSON array of mapping entries.")] DynamizationMapping[]? mappingEntries = null,
            bool confirmDelete=false,
            bool dryRun=true)
            => UnifiedHmiContract
                .Run("ManageUnifiedDynamization", !dryRun && !WriteStages.IsReadAction("ManageUnifiedDynamization", action), true, () =>
                    ManageUnifiedDynamization(softwarePath, V4Json.Serialize(objectPath), propertyName, action, dynamizationKind, V4Json
                        .Serialize(properties ?? new AttributeMap<Scalar>(new Dictionary<string, Scalar>())), UnifiedHmiContract.MappingEntries(mappingEntries),
                        confirmDelete, dryRun));

        public ResponseMessage ManageUnifiedDynamization(string softwarePath,
            string objectPathJson,
            string propertyName,
            string action="read",
            string dynamizationKind="",
            string propertiesJson="{}",
            string mappingEntriesJson="[]",
            bool confirmDelete=false,
            bool dryRun=true)
            => _service
                .ManageUnifiedDynamization(softwarePath,objectPathJson,propertyName,action,dynamizationKind,propertiesJson,mappingEntriesJson,confirmDelete,
                    dryRun);

        [McpServerTool(Name="ManageUnifiedScreenLayout"),
                Description("[L2][HMI-Unified][WRITE] Exact Unified screen: read scalars incl. background colors and size, update public scalar/Color " +
                "properties, resize (native ResizeScreen to device display), rename, create (path to a Screens composition plus name) or delete " +
                "(confirmDelete=true; removes all items). No screen copy/duplicate exists in the public V21/V20 API; layout-field export/import is the " +
                "SiVArc option's LayoutData screen service[[ManageSivarcScreenLayout| (ManageSivarcScreenLayout, V21)]]. Default preview; readback " +
                "verified; no save/compile/download. " +
                "Current native policy; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ManageUnifiedScreenLayoutV4(
            string softwarePath,
            [Description("Property steps from Unified software to a named screen, or to its Screens collection for create.")] PropertyStep[] objectPath,
            [Description("action: the operation to perform - read | create | rename | update | resize | delete.")] string action="read",
            [Description("create and rename only: the new screen name.")] string name="",
            [Description("Writable scalar or color fields on the selected Unified screen, such as its background color. Use #AARRGGBB for colors.")]
            AttributeMap<Scalar>? properties = null,
            bool confirmDelete=false,
            bool dryRun=true)
            => UnifiedHmiContract
                .Run("ManageUnifiedScreenLayout", !dryRun && !WriteStages.IsReadAction("ManageUnifiedScreenLayout", action), true, () =>
                    ManageUnifiedScreenLayout(softwarePath, V4Json.Serialize(objectPath), action, name, V4Json
                        .Serialize(properties ?? new AttributeMap<Scalar>(new Dictionary<string, Scalar>())), confirmDelete, dryRun));

        public ResponseMessage ManageUnifiedScreenLayout(string softwarePath,
            string objectPathJson,
            string action="read",
            string name="",
            string propertiesJson="{}",
            bool confirmDelete=false,
            bool dryRun=true)
            => _service.ManageUnifiedScreenLayout(softwarePath,objectPathJson,action,name,propertiesJson,confirmDelete,dryRun);

        [McpServerTool(Name="ManageUnifiedListEntries"),
                Description("[L2][HMI-Unified][WRITE] Locate one exact textLists/graphicLists/systemTextLists list and report its public shape and official " +
                "self-description. The public V21/V20 HmiUnified.TextGraphicList API exposes no entry composition, so create/update/delete of entries return " +
                "NotSupported without changing anything; use ExportUnifiedEngineeringList/ImportUnifiedEngineeringList for entry content. Default preview.")]
        public CallToolResult ManageUnifiedListEntriesV4(
            string softwarePath,
            [Description("Kind of list that holds the entries; graphicLists needs V21.")] string category,
            [Description("Exact list name from ListUnifiedEngineeringObjects.")] string listName,
            [Description("action: the operation to perform - read | create | update | delete.")] string action="read",
            [Description("entryKey: key of the list entry.")] string entryKey="",
            [Description("entry: JSON object of the entry's properties.")] AttributeMap<Scalar>? entry = null,
            bool confirmDelete=false,
            bool dryRun=true)
            => UnifiedHmiContract
                .Run("ManageUnifiedListEntries", !dryRun && !WriteStages.IsReadAction("ManageUnifiedListEntries", action), false, () =>
                    ManageUnifiedListEntries(softwarePath, category, listName, action, entryKey, V4Json
                        .Serialize(entry ?? new AttributeMap<Scalar>(new Dictionary<string, Scalar>())), confirmDelete, dryRun));

        public ResponseMessage ManageUnifiedListEntries(string softwarePath,
            string category,
            string listName,
            string action="read",
            string entryKey="",
            string entryJson="{}",
            bool confirmDelete=false,
            bool dryRun=true)
            => _service.ManageUnifiedListEntries(softwarePath,category,listName,action,entryKey,entryJson,confirmDelete,dryRun);

        [McpServerTool(Name="GetUnifiedAlarmCommon"),
                Description("[L2][HMI-Unified][READ] Read-only HmiAlarmCommon dump: alarmClasses with the four AlarmStatusVisuals states (colors as " +
                "#AARRGGBB, flashing), or discreteAlarms/analogAlarms with AlarmBase scalars and every EventText/InfoText language. Exact optional name; " +
                "live offset/limit pagination; AlarmParameterTags excluded.")]
        public CallToolResult ReadUnifiedAlarmCommonV4(string softwarePath,[Description("Alarm objects to read.")] string category,
                [Description("Exact object name; empty reads all of the category.")] string name="",int offset=0,
                int limit=100)
            => UnifiedHmiContract
                .Run("GetUnifiedAlarmCommon", false, false, () => ReadUnifiedAlarmCommon(softwarePath, category, name, offset, limit), offset, limit);

        public ResponseMessage ReadUnifiedAlarmCommon(string softwarePath,string category,string name="",int offset=0,int limit=100)
            => _service.ReadUnifiedAlarmCommon(softwarePath,category,name,offset,limit);

        [McpServerTool(Name="GetUnifiedAuditSettings"),
                Description("[L2][HMI-Unified][READ] Read-only HmiAudit dump: alarmAuditClasses scalars (comment required, confirmation mode, GMP, function " +
                "rights) or auditTrails with nested Backup/Segment/Settings and log durations. Exact optional name; live offset/limit pagination; no edit.")]
        public CallToolResult ReadUnifiedAuditSettingsV4(string softwarePath,
                [Description("Audit objects to read; alarmAuditClasses needs V20+.")] string category,
                    [Description("Exact object name; empty reads all of the category.")] string name="",int offset=0,int limit=100)
            => UnifiedHmiContract
                .Run("GetUnifiedAuditSettings", false, false, () => ReadUnifiedAuditSettings(softwarePath, category, name, offset, limit), offset, limit);

        public ResponseMessage ReadUnifiedAuditSettings(string softwarePath,string category,string name="",int offset=0,int limit=100)
            => _service.ReadUnifiedAuditSettings(softwarePath,category,name,offset,limit);
    }
}
