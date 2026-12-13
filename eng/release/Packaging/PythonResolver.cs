using System;
using System.IO;
using System.Linq;

namespace TiaMcp.ReleaseTool;

// Also linked by the net48 harness. Only ordinary scripts may search PATH.
internal static class PythonResolver
{
    internal const string DecoderVariable = "TIA_MCP_DECODER_PYTHON";
    internal const string Help = "Pass -Python <absolute-python-path> or set " + DecoderVariable + ", PYTHON or TIA_MCP_TEST_PYTHON.";

    internal static string? Configured(string? option, Func<string, string?>? environment = null)
    {
        if (!string.IsNullOrWhiteSpace(option)) return option;
        environment ??= Environment.GetEnvironmentVariable;
        foreach (var name in new[] { DecoderVariable, "PYTHON", "TIA_MCP_TEST_PYTHON" })
        {
            var value = environment(name);
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }

    internal static bool IsAlias(string path) => path.Split('\\', '/').Contains("WindowsApps", StringComparer.OrdinalIgnoreCase);

    internal static string ForScript(string? option = null, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (Configured(option, environment) is string selected)
        {
            if (!Usable(selected))
                throw new InvalidOperationException("Invalid Python interpreter (WindowsApps aliases are unsupported): " + selected + ". " + Help);
            return selected;
        }

        return FindOnPath(environment("PATH") ?? "", Environment.CurrentDirectory);
    }

    internal static string FindOnPath(string path, string currentDirectory)
    {
        var current = currentDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var windows = Path.DirectorySeparatorChar == '\\';
        var names = windows ? new[] { "python.exe" } : new[] { "python", "python3" };
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var entry in path.Split(Path.PathSeparator))
        {
            var directory = entry.Trim().Trim('"');
            if (IsAlias(directory) || !Directory.Exists(directory) || !Absolute(directory)) continue;
            var full = Path.GetFullPath(directory);
            if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), current, comparison)) continue;
            foreach (var name in names)
            {
                var candidate = Path.Combine(full, name);
                if (Usable(candidate)) return candidate;
            }
        }
        throw new InvalidOperationException("No usable Python interpreter on PATH. " + Help);
    }

    private static bool Absolute(string path) => Path.IsPathRooted(path) &&
        (Path.DirectorySeparatorChar != '\\' || Path.GetPathRoot(path)!.Length >= 3);

    private static bool Usable(string path)
    {
        if (IsAlias(path) || !File.Exists(path) || !Absolute(path) || new FileInfo(path).Length == 0) return false;
#if NET
        if (!OperatingSystem.IsWindows())
            return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
#endif
        return string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);
    }
}
