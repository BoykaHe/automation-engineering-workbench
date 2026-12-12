using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-4C-5: the project-lifecycle facade (ProjectLifecycleOperations) and the session-owner state that stays in the engine.
public sealed class ProjectLifecycleSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static string Native(string file) => File.ReadAllText(Path.Combine(Root, "src", "Openness", "Adapters", "Native", file));
    private const string GuardsFile = "src/Openness/Adapters/Native/Session/AdapterRoot.PortalSession.cs";

    private static IEnumerable<(string Relative, string Source)> AdapterSources()
        => new[] { Path.Combine(Root, "src", "Openness", "Adapters", "Native"), Path.Combine(Root, "src", "Openness", "Adapters", "Session") }
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder))
            .Select(file => (Path.GetRelativePath(Root, file).Replace('\\', '/'), File.ReadAllText(file)));

    // ARCH-4C-5 (plan section 1.4 row 16, Q1): besides the engine and the context itself, only the project-lifecycle facade may
    // replace the session portal or project, and only engine partials record attach, bind, adopt, unbind and detach.
    [Fact]
    public void Only_the_engine_and_the_lifecycle_facade_replace_session_handles_and_only_the_engine_records_the_binding()
    {
        var bindings = new List<string>();
        foreach (var (relative, source) in AdapterSources())
        {
            if (Regex.IsMatch(source, @"\blifecycle\.(?:Attached|Bound|Unbound|Detached|Adopt)\(")
                && !Regex.IsMatch(source, @"\bpartial\s+class\s+AdapterRoot\b"))
                bindings.Add(relative);
        }
        var handles = HandleSetterFiles(AdapterSources());
        Assert.Empty(handles);
        Assert.Empty(bindings);
        // ARCH-4D-5d: the engine root file AdapterRoot.PortalSession.cs (ShutdownPortal) cleared the handles through the removed engine
        // forwarders; it now clears them through the context, and only ever to null.
        var guardsWrites = Regex.Matches(File.ReadAllText(Path.Combine(Root, GuardsFile)), @"\b(?:SetPortal|SetProject)\([^)]*\)")
            .Select(match => match.Value).ToArray();
        Assert.Equal(new[] { "SetPortal(null)", "SetProject(null)" }, guardsWrites);
        // ARCH-TAIL-1a: the multiuser local session too, after the portal and the project.
        var allGuardsWrites = Regex.Matches(File.ReadAllText(Path.Combine(Root, GuardsFile)), HandleSetter + @"[^)]*\)")
            .Select(match => match.Value).ToArray();
        Assert.Equal(new[] { "SetPortal(null)", "SetProject(null)", "SetLocalSession(null)" }, allGuardsWrites);
        string ports = Native("Session/ProjectLifecycleOperations.Ports.cs");
        Assert.Contains("private TiaPortal? portal { get => domains.Context.Portal; set => domains.Context.SetPortal(value); }", ports,
            StringComparison.Ordinal);
        Assert.Contains("private bool? ownsPortal { get => domains.Context.OwnsPortal; set => domains.Context.OwnsPortal = value; }", ports,
            StringComparison.Ordinal);
        Assert.Contains("private bool workerStartedPortal { get => domains.Root.WorkerStartedPortal; set => domains.Root.WorkerStartedPortal"
            + " = value; }", ports, StringComparison.Ordinal);
        Assert.Contains("private IPlcBindingView lifecycle => domains.Context.Binding;", ports, StringComparison.Ordinal);
        Assert.Contains("internal bool WorkerStartedPortal { get => workerStartedPortal; set => workerStartedPortal = value; }",
            Native("Session/AdapterRoot.PortalSession.cs"), StringComparison.Ordinal);
    }

    // ARCH-4C-5 (plan Q1): the four host-callback receivers stay engine members; the worker wires the lifecycle callbacks on the
    // facade in the former statement order, and HostObserve status, group and session.ValidateAutomationContext read the facade.
    [Fact]
    public void Lifecycle_host_callbacks_stay_on_the_engine_and_the_worker_reads_the_facade()
    {
        string adopters = Native("Session/AdapterRoot.ProjectLifecycle.cs");
        Assert.Matches(@"\bpartial\s+class\s+AdapterRoot\b", adopters);
        foreach (string method in new[] { "AdoptCreatedProjectLifecycleProcess(int processId, long processStartTicks)",
            "RefreshProjectLifecyclePath()", "AdoptProjectLifecycleRetrieved(object returned)", "ReleaseProjectLifecycleProject()" })
        {
            Assert.Contains("public void " + method, adopters, StringComparison.Ordinal);
            Assert.DoesNotContain("void " + method, Native("Session/ProjectLifecycleOperations.cs"), StringComparison.Ordinal);
        }
        string program = File.ReadAllText(Path.Combine(Root, "src", "Openness", "PlcWorker", "Program.cs"));
        string[] order = { "engine.ProjectLifecycle.ProjectLaunchWithUserInterface = options.WithUi;",
            "engine.ProjectLifecycle.ProjectEnsureGroup = () =>", "engine.ProjectLifecycle.ProjectConnectionCreated = connection =>",
            "engine.AdoptCreatedProjectLifecycleProcess(processId, session.ReserveCreatedProcess(processId));",
            "engine.ProjectLifecycle.ProjectRetrieved = engine.AdoptProjectLifecycleRetrieved;",
            "engine.ProjectLifecycle.ProjectSavedAs = engine.RefreshProjectLifecyclePath;",
            "engine.ProjectLifecycle.ProjectReleased = engine.ReleaseProjectLifecycleProject;",
            "primitive => engine.ProjectLifecycle.ProjectScaffoldOperation = primitive" };
        int at = -1;
        foreach (string statement in order)
        {
            int next = program.IndexOf(statement, StringComparison.Ordinal);
            Assert.True(next > at, statement);
            at = next;
        }
        string observations = File.ReadAllText(Path.Combine(Root, "src", "Openness", "PlcWorker", "WorkerObservations.cs"));
        Assert.Contains("var cached = JsonSerializer.SerializeToNode(engine.ProjectLifecycle.ReadProjectLifecycleBinding());", observations,
            StringComparison.Ordinal);
        Assert.Contains("FixGroup = engine.ProjectLifecycle.EnsureOpennessUserGroup,", observations, StringComparison.Ordinal);
        Assert.Contains(".SerializeToNode(engine.ProjectLifecycle.ValidateAutomationContext((string?)values[\"plc\"]!,"
            + " (string?)values[\"hmi\"]!));", observations, StringComparison.Ordinal);
    }

    // The session-handle setters of OpennessSessionContext (ARCH-TAIL-1a: the multiuser local session is a session handle too).
    private const string HandleSetter = @"\b(?:SetPortal|SetProject|SetLocalSession)\(";

    // The adapter files outside the engine's lifecycle partials, the context itself, the lifecycle facade and AdapterRoot.PortalSession.cs
    // that call a session-handle setter. ARCH-TAIL-1k renamed every engine partial to AdapterRoot.<responsibility>.cs; the exempt
    // partials stay the five that carried the AdapterRoot prefix before, so the renamed ones are still scanned.
    private static readonly string[] LifecyclePartials = { "AdapterRoot.cs", "AdapterRoot.CloseProject.cs", "AdapterRoot.Project.cs",
        "AdapterRoot.ProjectLifecycle.cs", "AdapterRoot.ProjectSelection.cs" };

    private static List<string> HandleSetterFiles(IEnumerable<(string Relative, string Source)> sources)
    {
        var handles = new List<string>();
        foreach (var (relative, source) in sources)
        {
            string name = Path.GetFileName(relative);
            if (Regex.IsMatch(source, HandleSetter) && !LifecyclePartials.Contains(name, StringComparer.Ordinal)
                && name != "OpennessSessionContext.cs" && !name.StartsWith("ProjectLifecycleOperations", StringComparison.Ordinal)
                && relative != GuardsFile)
                handles.Add(relative);
        }
        return handles;
    }

    // ARCH-TAIL-1a: a planted local-session setter outside the allowed files fails the scan like a portal or project setter.
    [Fact]
    public void A_planted_local_session_setter_fails_the_handle_scan()
    {
        foreach (string call in new[] { "domains.Context.SetLocalSession(null);", "domains.Context.SetProject(null);" })
        {
            var planted = AdapterSources().Append(("src/Openness/Adapters/Native/Session/NewSession.cs", "class NewSession { void Close() { " + call + " } }"));
            Assert.Equal(new[] { "src/Openness/Adapters/Native/Session/NewSession.cs" }, HandleSetterFiles(planted));
        }
    }

    // ARCH-TAIL-1a: the captured worker project handle is forgotten with the binding when a capture finds no project and when the
    // shared session is invalidated, so a later refresh compares against no stale handle.
    [Fact]
    public void Worker_project_handle_is_cleared_with_the_binding()
    {
        string callbacks = File.ReadAllText(Path.Combine(Root, "src", "Openness", "Adapters", "Session", "AdapterRoot.WorkerSession.cs"));
        Assert.Contains("_workerBinding = null;\n            if (sessionContext.Project == null) { _workerProject = null; return; }",
            AdapterSourceList.BlockAfter(callbacks.Replace("\r\n", "\n", StringComparison.Ordinal), "private void CaptureWorkerSessionBinding()"),
            StringComparison.Ordinal);
        string invalidate = Regex.Replace(AdapterSourceList.BlockAfter(Native("Session/AdapterRoot.cs"), "public void InvalidateSharedSession()"),
            @"\s+", " ");
        Assert.EndsWith("#if PROJECT_MULTIUSER sessionContext.SetLocalSession(null); #endif #if WORKER_SESSION_LIFECYCLE _workerProject = null;"
            + " #endif }", invalidate, StringComparison.Ordinal);
    }

    // ARCH-4C-5 review: the engine's DisconnectCore hands the session's ownsPortal and workerStartedPortal flags to PlcDisconnectState
    // unchanged (the Adapters.Contracts disconnect test feeds the same two flags to the same call).
    [Fact]
    public void Disconnect_passes_the_portal_ownership_flags_to_the_disconnect_state()
    {
        string core = AdapterSourceList.BlockAfter(Native("Session/AdapterRoot.cs"), "private PlcDisconnectResult DisconnectCore(bool userRequested)");
        // ARCH-4D-5d: the flags and the portal are read through the session context (the 4A-1 forwarders ownsPortal and portal are
        // gone); the call is compared with its line breaks collapsed, and now pins its last argument too.
        Assert.Contains("bool started = sessionContext.OwnsPortal==true && workerStartedPortal && lifecycle.ProcessId.HasValue"
            + " && disconnect.Result==null;", core, StringComparison.Ordinal);
        Assert.Contains("var result=disconnect.Execute(lifecycle.ProcessId,sessionContext.OwnsPortal,()=>{ ReleasePortalEvents();"
            + " sessionContext.Portal!.Dispose(); }, false,workerStartedPortal,started && OwnedPortalHasOpenProjects());",
            Regex.Replace(core, @"\s+", " "), StringComparison.Ordinal);
    }

    private static readonly HashSet<string> KnownOwnershipSetters = new(StringComparer.Ordinal) {
        // ARCH-4D-5d: the engine's forwarder ownsPortal (PlcFoundationEngine.cs, now AdapterRoot.cs) is gone; its one true write is now this property write.
        "src/Openness/Adapters/Native/Session/AdapterRoot.ProjectLifecycle.cs:AdoptCreatedProjectLifecycleProcess:OwnsPortal",
        "src/Openness/Adapters/Native/Session/ProjectLifecycleOperations.Ports.cs:ownsPortal:OwnsPortal",
        "src/Openness/Adapters/Native/Session/ProjectLifecycleOperations.Ports.cs:workerStartedPortal:WorkerStartedPortal"
    };

    // Every assignment to an OwnsPortal or WorkerStartedPortal property (other than false) in the adapter and worker sources, as
    // file:enclosing member:property. NoSessionLockSources.RequireKnownPortalStarts maps the true writes of both spellings to the
    // recovery guard.
    private static string[] OwnershipSetterSites(IEnumerable<(string Relative, string Source)> sources)
    {
        var found = new List<string>();
        foreach (var (relative, source) in sources)
        {
            // Every release branch, including branches inactive in this test build.
            string allBranches = Regex.Replace(source, @"(?m)^[ \t]*#(?:if|elif|else|endif|define|undef)\b[^\r\n]*", "");
            foreach (var assignment in CSharpSyntaxTree.ParseText(allBranches).GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                string? name = assignment.Left switch {
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                    _ => null
                };
                if (name is not ("OwnsPortal" or "WorkerStartedPortal") || assignment.Right.IsKind(SyntaxKind.FalseLiteralExpression)) continue;
                var owner = assignment.Ancestors().FirstOrDefault(node => node is MemberDeclarationSyntax and not TypeDeclarationSyntax);
                string member = owner switch {
                    PropertyDeclarationSyntax property => property.Identifier.ValueText,
                    MethodDeclarationSyntax method => method.Identifier.ValueText,
                    ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
                    _ => "?"
                };
                found.Add(relative + ":" + member + ":" + name);
            }
        }
        return found.Order(StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<(string Relative, string Source)> OwnershipSources()
        => AdapterSources().Concat(Directory.EnumerateFiles(Path.Combine(Root, "src", "Openness", "PlcWorker"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder))
            .Select(file => (Path.GetRelativePath(Root, file).Replace('\\', '/'), File.ReadAllText(file))));

    // ARCH-4C-5 review: portal ownership is written through a property only by the engine's own shim and the lifecycle facade's two
    // port shims; any other OwnsPortal or WorkerStartedPortal setter call bypasses the known portal starts.
    [Fact]
    public void Portal_ownership_properties_are_set_only_by_the_known_shims()
        => Assert.Equal(KnownOwnershipSetters.Order(StringComparer.Ordinal), OwnershipSetterSites(OwnershipSources()));

    [Fact]
    public void A_planted_portal_ownership_setter_fails_the_contract()
    {
        var sources = OwnershipSources().Append(("src/Openness/Adapters/Native/Session/NewPortal.cs",
            "class NewPortal { void Start() {\n#if TIA21\n domains.Root.WorkerStartedPortal = true; domains.Context.OwnsPortal = started;\n#endif\n} }"));
        var sites = OwnershipSetterSites(sources);
        Assert.Contains("src/Openness/Adapters/Native/Session/NewPortal.cs:Start:WorkerStartedPortal", sites);
        Assert.Contains("src/Openness/Adapters/Native/Session/NewPortal.cs:Start:OwnsPortal", sites);
        Assert.NotEqual(KnownOwnershipSetters.Order(StringComparer.Ordinal), sites);
    }
}
