using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using ModelContextProtocol.Server;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Shared.ModelContextProtocol;
using TiaMcp.ToolPipeline.Siemens.Services;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class UnifiedScreenItemsTools
    {
        private readonly UnifiedScreenItemsService _service;

        public UnifiedScreenItemsTools(UnifiedScreenItemsService service) => _service = service;

        [McpServerTool(Name="DescribeUnifiedScreenItemType"),
                Description("[L2][HMI-Unified][READ] Typed catalog and schema of WinCC Unified screen item types from the loaded official API (no project " +
                "needed): empty itemType lists every concrete UI.Shapes / UI.Widgets / UI.Controls / UI.Screens item type and the explicitly admitted " +
                "UI.Base custom web control/widget containers with its IHmi*Feature interfaces; a name (HmiCircle, Circle, Widgets.HmiSlider or full CLR " +
                "name) returns its properties classified as scalar/color/multilingual/part/collection/reference with CLR type, enum values, writability, " +
                "part sub-properties to depth, event types and Delete availability. Use before ManageUnifiedScreenItem so property names and enums are exact.")]
        public CallToolResult DescribeUnifiedScreenItemTypeV4(
            [Description("Item type such as HmiCircle or Widgets.HmiSlider; empty lists every type.")] string itemType="",
            [Description("depth: how deep to describe nested items (0 = the item itself).")] int depth=2)
            => UnifiedHmiContract.Run("DescribeUnifiedScreenItemType", false, false, () => DescribeUnifiedScreenItemType(itemType, depth));

        public ResponseMessage DescribeUnifiedScreenItemType(string itemType="",
            int depth=2)
            => _service.DescribeUnifiedScreenItemType(itemType,depth);

        [McpServerTool(Name="ManageUnifiedScreenItem"),
                Description("[L2][HMI-Unified][WRITE] Any screen item type on one exact Unified screen (screenPath = absolute /Group/Screen; relative and " +
                "backslash paths are refused): list (name/type/geometry, paged), read (scalars, #AARRGGBB colors, parts and collections to depth, every " +
                "MultilingualText language, features, event/dynamization counts), create (itemType from DescribeUnifiedScreenItemType via native " +
                "Create<T>(name) or Create<T>(name, containedType) for faceplate/custom widget containers, with initial properties; the three container " +
                "types require a verbatim containedType copied from an existing container, every other type refuses it), update, delete " +
                "(confirmDelete=true). properties accepts scalars or one level of parts ({\"Font\":{\"Size\":14},\"BackColor\":\"#FF0000FF\"}) and " +
                "multilingual texts per culture ({\"Text\":{\"en-US\":\"Start\"}}); at most 50 leaves, every leaf is read back. Default preview; no " +
                "save/compile/download. Events: ManageUnifiedEvent; dynamizations: ManageUnifiedDynamization. Current native policy; " +
                "real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ManageUnifiedScreenItemV4(
            string softwarePath,
            string screenPath,
            [Description("action: the operation to perform - read | list | create | update | delete.")] string action="read",
            [Description("Exact screen item name; not needed for list.")] string itemName="",
            [Description("create only: type from DescribeUnifiedScreenItemType, e.g. Widgets.HmiIOField.")] string itemType="",
            [Description("Screen-item fields for create or update. Use nested objects for parts such as Font and culture keys for multilingual Text.")]
            CompositeAttributeMap? properties=null,
            [Description("depth: how deep to describe nested items (0 = the item itself).")] int depth=2,
            bool confirmDelete=false,
            int offset=0,
            int limit=100,
            bool dryRun=true,
            [Description("containedType: required only for HmiFaceplateContainer, HmiCustomWebControlContainer and HmiCustomWidgetContainer; copy the exact " +
                "value from an existing container read. Passed verbatim, 1..4096 characters, no control characters. Refused for every other type, including " +
                "previews.")] string containedType=
                "")
            => UnifiedHmiContract.Run("ManageUnifiedScreenItem", !dryRun && !WriteStages.IsReadAction("ManageUnifiedScreenItem", action), true,
                () => ManageUnifiedScreenItem(softwarePath,screenPath,action,itemName,itemType,
                    V4Json.Serialize(properties ?? new CompositeAttributeMap(Array.Empty<KeyValuePair<string, CompositeAttributeValue>>())),
                    depth,confirmDelete,offset,limit,dryRun,containedType), offset, limit);

        public ResponseMessage ManageUnifiedScreenItem(string softwarePath, string screenPath, string action="read", string itemName="", string itemType="",
            string propertiesJson="{}", int depth=2, bool confirmDelete=false, int offset=0, int limit=100, bool dryRun=true, string containedType="")
            => _service
                .ManageUnifiedScreenItem(softwarePath,screenPath,action,itemName,itemType,propertiesJson,depth,confirmDelete,offset,limit,dryRun,containedType);

        internal static Error? ValidateProperties(Type type, CompositeAttributeMap properties)
            => UnifiedHmiPropertyPolicy.ValidateProperties(type, properties);
    }
}
