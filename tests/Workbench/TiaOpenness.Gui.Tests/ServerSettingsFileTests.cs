using System.IO;
using Xunit;
using TiaOpenness.Gui.Configuration;

namespace TiaOpenness.Gui.Tests;

// A tested address saves only address and port; client.json keeps writing null for the release key and TIA path.
public sealed class ServerSettingsFileTests
{
    [Fact]
    public void Client_connection_file_keeps_null_release_key_and_tia_path()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tia-client-json-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(directory, "client.json");
            Directory.CreateDirectory(directory);
            ConfigCore.AtomicJson(path, new ServerSettings { Address = "127.0.0.1", Port = 8765 });
            Assert.Equal(
                """{"Version":0,"ReleaseKey":null,"EffectiveReleaseKey":"0","Address":"127.0.0.1","Port":8765,"TiaPath":null}""",
                File.ReadAllText(path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
