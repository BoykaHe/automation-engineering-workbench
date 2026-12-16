using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
        public string Text { get; set; } = "";
        public bool KnowHowProtected { get; set; }
        public IReadOnlyList<LibraryBlockMember> Members { get; set; } = Array.Empty<LibraryBlockMember>();
    }

    public sealed partial class StandardPackageStore
    {
        /// <summary>
        /// The source the interface card of this block was read from, or null when the package only refers to a library on the computer.
        /// Of an SCL file with several declarations only this block's is returned.
        /// </summary>
        public LibraryBlockSource? LibrarySource(string id, string version, string block)
        {
            var package = Find(id, version).Package;
            if (!IsComponentLibrary(package)) throw new ArgumentException("Only component libraries have block sources.", nameof(id));
            var card = LibraryInterfaceIndexer.Index(package).Cards.SingleOrDefault(c => c.Name == block)
                ?? throw new ArgumentException(block + " is not a block of this component library.", nameof(block));
            if (card.Document is not { } document) return null;
            byte[] bytes = package.ReadFile(document.SourcePath);
            // The indexer reads each SCL declaration alone, under the path of its file.
            string text = document.Format == "SCL"
                ? GenerationScl.Declarations(bytes).First(d => OfflineAnalysisLogic.ParseText(d.Content, document.SourcePath).BlockName == block).Content
                : new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿');
            return new LibraryBlockSource
            {
                Format = document.Format, Language = document.Language, Text = text,
                KnowHowProtected = ReusableBlockExtractor.KnowHow(document, document.Format == "SimaticML" ? null : text),
                Members = document.Members
                    .Select(m => new LibraryBlockMember { Path = m.Path, Type = m.Datatype, StartValue = m.StartValue }).ToArray()
            };
        }
    }
}
