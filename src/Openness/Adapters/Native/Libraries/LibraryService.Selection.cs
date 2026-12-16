using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.Library.Types;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Libraries;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    public sealed partial class LibraryOperations
    {
        internal static (string Name, object Collection, object? Target) SelectLibraryFolder(string path, string action, System.Func<string, object> parentAt)
        {
            var parts = PlcGroupOperations.Parts(path, rootAllowed: action == "read");
            var parent = parentAt(string.Join("/", parts.Take(parts.Length - 1)));
            var folders = PlcGroupOperations.Get(parent, "Folders");
            string name = parts.LastOrDefault() ?? "";
            return (name, folders, parts.Length == 0 ? parent : PlcGroupOperations.Find(folders, name));
        }

        internal static System.Version ReleaseVersion(string newVersion, LibraryType type, LibraryTypeVersion selected)
            => LibraryPolicy.ReleaseVersion(newVersion, selected.VersionNumber, PlcGroupOperations.Items(type.Versions).Cast<LibraryTypeVersion>()
                .Select(v => v.VersionNumber).Where(number => number != selected.VersionNumber));

        internal static Dictionary<string, object?> MasterCopyRow(MasterCopy copy, System.Func<object?, object?> render)
        {
            var row = new Dictionary<string, object?>
            {
                ["name"] = copy.Name, ["author"] = copy.Author, ["creationDate"] = render(copy.CreationDate)
            };
            try
            {
                row["contents"] = new List<object?>(PlcGroupOperations.Items(copy.ContentDescriptions).Cast<MasterCopyContentDescription>()
                    .Select(c => (object)new Dictionary<string, object?> { ["contentName"] = c.ContentName, ["contentType"] = c.ContentType?.FullName })
                    .ToArray());
            }
            catch (System.Exception ex) { row["contentsError"] = ex.GetBaseException().Message; }
            return row;
        }

        internal static void RequireSelectedTypes(IEnumerable<ILibraryTypeOrFolderSelection> selection)
        {
            bool ContainsType(LibraryTypeFolder folder) => PlcGroupOperations.Items(folder.Types).Any()
                || PlcGroupOperations.Items(folder.Folders).Cast<LibraryTypeUserFolder>().Any(ContainsType);
            if (!selection.Any(item => item is LibraryType || item is LibraryTypeFolder folder && ContainsType(folder)))
                throw AdapterPreconditionException.Failed("The resolved library selection contains no types.", "empty-type-selection", "selection");
        }
    }
}
