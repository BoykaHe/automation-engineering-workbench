using TiaMcp.Tests.Shared;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ADR 0061: the Workbench gives an address. It never looks for, reads or writes the configuration of an AI client.
public sealed class WorkbenchClientFileSources
{
    // The folders, files and variables the removed client page knew.
    private static readonly string[] Names = [".claude.json", "claude_desktop_config", "CODEX_HOME", ".codex", "config.toml", ".gemini", ".cursor", ".qwen",
        "KIMI_CODE_HOME", ".kimi-code", ".codebuddy", "opencode.json", ".config/opencode", "mcp.json", "mcp_servers", "Code - Insiders", "Microsoft VS Code",
        "first-connect.json"];

    [Fact]
    public void Workbench_sources_name_no_AI_client_file()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory);
        var files = Directory.EnumerateFiles(Path.Combine(root, "src/Workbench"), "*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".xaml" or ".csproj" or ".json" or ".resx"
                && !file.Split(Path.DirectorySeparatorChar).Any(TestPaths.IsOutputFolder)).ToArray();
        Assert.True(files.Length > 100, "The Workbench sources were not found.");
        foreach (string file in files)
        {
            string source = Repository.ReadSource(file);
            foreach (string name in Names)
                Assert.False(source.Contains(name, StringComparison.OrdinalIgnoreCase), Path.GetRelativePath(root, file).Replace('\\', '/') + ": " + name);
        }
    }

    // Every client keeps its files under the user's profile folder. Only the redactor needs that folder, to remove it from texts.
    [Fact]
    public void Workbench_sources_do_not_ask_for_the_user_profile_folder()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src/Workbench"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(TestPaths.IsOutputFolder)))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative == "src/Workbench/Core/Environment/DiagnosticRedactor.cs") continue;
            string source = Repository.ReadSource(file);
            foreach (string name in new[] { "SpecialFolder.UserProfile", "\"USERPROFILE\"", "%USERPROFILE%" })
                Assert.False(source.Contains(name, StringComparison.Ordinal), relative + ": " + name);
        }
    }

    // The command line and the stdio relay keep their own support for clients; the Workbench must not reach it through them.
    [Fact]
    public void Workbench_sources_do_not_call_the_command_line_installer_or_the_relay()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src/Workbench"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(TestPaths.IsOutputFolder)))
        {
            string source = Repository.ReadSource(file);
            foreach (string name in new[] { "McpConfigInstaller", "install-mcp", "\"--relay\"" })
                Assert.False(source.Contains(name, StringComparison.Ordinal), Path.GetRelativePath(root, file).Replace('\\', '/') + ": " + name);
        }
    }
}
