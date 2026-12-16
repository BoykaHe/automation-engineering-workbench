using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TiaMcp.Core.Security;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.Logic.Generation
{
    /// <summary>A member of a library block's declaration, nested ones with their path.</summary>
    public sealed class LibraryBlockMember
    {
        public string Path { get; set; } = "";
        public string Type { get; set; } = "";
        public string StartValue { get; set; } = "";
    }

    /// <summary>The source of one library block as the package carries it.</summary>
    public sealed class LibraryBlockSource
    {
        /// <summary>SimaticML, S7DCL, SCL or STL.</summary>
        public string Format { get; set; } = "";
        public string Language { get; set; } = "";
        /// <summary>The file as it is; of an SCL file with several declarations the part of this block with the comments above it.</summary>
        public string Text { get; set; } = "";
        /// <summary>The .s7res text of an S7DCL document: the titles and comments behind its MLC identifiers.</summary>
        public string Resources { get; set; } = "";
        public bool KnowHowProtected { get; set; }
        public IReadOnlyList<LibraryBlockMember> Members { get; set; } = Array.Empty<LibraryBlockMember>();
    }

    public sealed partial class StandardPackageStore
    {
        /// <summary>
        /// The source the interface card of this block was read from, or null when the package only refers to a library on the computer.
        /// Loads only the package in this folder, which Libraries reported for the identity.
        /// </summary>
        public LibraryBlockSource? LibrarySource(string directory, string id, string version, string block, CancellationToken token = default)
        {
            string folder = Path.GetFullPath(directory);
            if (!PathContainment.IsWithin(folder, UserRoot, allowRoot: false,
                Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException("The package is not in the user package store.", nameof(directory));
            Safe(folder);
            token.ThrowIfCancellationRequested();
            var package = StandardPackageLoader.LoadDirectory(folder);
            if (!IsComponentLibrary(package) || package.Manifest.Id != id || package.Manifest.Version != version)
                throw new ArgumentException("The folder no longer contains component library " + id + " " + version + ".", nameof(directory));
            token.ThrowIfCancellationRequested();
            var card = LibraryInterfaceIndexer.Index(package).Cards.SingleOrDefault(c => c.Name == block)
                ?? throw new ArgumentException(block + " is not a block of this component library.", nameof(block));
            if (card.Document is not { } document) return null;
            string text = Text(package.ReadFile(document.SourcePath));
            string resources = document.SourcePath.Substring(0, document.SourcePath.Length - Path.GetExtension(document.SourcePath).Length) + ".s7res";
            return new LibraryBlockSource
            {
                Format = document.Format, Language = document.Language, Text = document.Format == "SCL" ? Declaration(text, document) : text,
                Resources = document.Format == "S7DCL" && package.FileNames.Contains(resources) ? Text(package.ReadFile(resources)) : "",
                KnowHowProtected = ReusableBlockExtractor.KnowHow(document, document.Format == "SimaticML" ? null : text),
                Members = document.Members
                    .Select(m => new LibraryBlockMember { Path = m.Path, Type = m.Datatype, StartValue = m.StartValue }).ToArray()
            };

            static string Text(byte[] bytes) => new UTF8Encoding(false, true).GetString(bytes).TrimStart('\ufeff');
        }

        // The declarations are found in text with normalized line ends; the part is cut from the original one.
        private static string Declaration(string text, OfflineAnalysisLogic.BlockDocument document)
        {
            var declarations = GenerationScl.Declarations(Encoding.UTF8.GetBytes(text));
            if (declarations.Count == 1) return text;
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            int start = 0;
            foreach (var declaration in declarations)
            {
                string content = declaration.Content.TrimEnd('\n');
                int end = normalized.IndexOf(content, start, StringComparison.Ordinal) + content.Length;
                if (end < normalized.Length && normalized[end] == '\n') end++;
                if (OfflineAnalysisLogic.ParseText(declaration.Content, document.SourcePath).BlockName == document.BlockName)
                {
                    while (start < end && normalized[start] == '\n') start++;
                    int from = Original(start);
                    return text.Substring(from, Original(end) - from);
                }
                start = end;
            }
            return text;

            int Original(int position)
            {
                int index = 0;
                for (int i = 0; i < position; i++) index += text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
                return index;
            }
        }
    }
}
