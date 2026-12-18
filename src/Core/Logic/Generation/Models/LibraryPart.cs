using System.Collections.Generic;
using System.Text.Json;

namespace TiaMcp.Logic.Generation
{
    public sealed class LibraryPart
    {
        public List<LibraryPartTypesItem> Types { get; set; } = new List<LibraryPartTypesItem>();
        public List<LibraryPartLibrariesItem> Libraries { get; set; } = new List<LibraryPartLibrariesItem>();
    }

    public sealed class LibraryPartTypesItem
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Version { get; set; } = "";
        public LibraryPartTypesItemInterface Interface { get; set; } = new LibraryPartTypesItemInterface();
        public List<LibraryPartTypesItemImplementationsItem> Implementations { get; set; } = new List<LibraryPartTypesItemImplementationsItem>();
        public Dictionary<string, string>? Title { get; set; }
        public Dictionary<string, string>? Description { get; set; }
        public string? ReturnType { get; set; }
        public List<string>? Requires { get; set; }
        public LibraryPartCallContract? CallContract { get; set; }
        public LibraryPartSimulation? Simulation { get; set; }
        public List<LibraryPartHardwareRule>? HardwareMatch { get; set; }
    }

    // Component-library call contract; never part of the plan fingerprints.
    public sealed class LibraryPartCallContract
    {
        public LibraryPartCallContractTrigger? Trigger { get; set; }
        public List<string>? RequiredObClasses { get; set; }
        public List<List<string>>? MutuallyExclusivePins { get; set; }
        public Dictionary<string, string>? RecommendedDefaults { get; set; }
    }

    public sealed class LibraryPartCallContractTrigger
    {
        public string Pin { get; set; } = "";
        public string Kind { get; set; } = "";
    }

    // Component-library plant model: tag fields hold {"pin":"Name"}. Never part of the plan fingerprints.
    public sealed class LibraryPartSimulation
    {
        public List<JsonElement> Components { get; set; } = new List<JsonElement>();
        public List<JsonElement>? Smoke { get; set; }
        public string? Note { get; set; }
    }

    // The library author's own pairing rule; all given conditions must hold. Never part of the plan fingerprints.
    public sealed class LibraryPartHardwareRule
    {
        public string? OrderNumberPrefix { get; set; }
        public string? GsdTypeIdentifierPrefix { get; set; }
        public int? TelegramNumber { get; set; }
        public string? TelegramType { get; set; }
        public string? Note { get; set; }
    }

    public sealed class LibraryPartTypesItemInterface
    {
        public List<InterfaceMember>? In { get; set; }
        public List<InterfaceMember>? Out { get; set; }
        public List<InterfaceMember>? InOut { get; set; }
        public List<InterfaceMember>? Static { get; set; }
    }

    public sealed class LibraryPartTypesItemImplementationsItem
    {
        public JsonElement Releases { get; set; }
        public string Kind { get; set; } = "";
        public List<string>? Files { get; set; }
        public string? Library { get; set; }
        public string? TypePath { get; set; }
        public string? VersionRange { get; set; }
        public string? MasterCopyPath { get; set; }
        public Dictionary<string, string>? InterfaceMap { get; set; }
    }

    public sealed class LibraryPartLibrariesItem
    {
        public string Id { get; set; } = "";
        public string Provision { get; set; } = "";
        public Dictionary<string, string> FileNames { get; set; } = new Dictionary<string, string>();
        public string? Note { get; set; }
        public string? License { get; set; }
    }
}
