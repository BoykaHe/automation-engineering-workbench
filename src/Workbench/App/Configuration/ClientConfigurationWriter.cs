using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Configuration
{
    // The client-configuration write flow shared by the MCP & clients page and the setup wizard: prepare one change per
    // distinct file, show the files and migrations for confirmation, then apply each change with its backup.
    public sealed class ClientConfigurationWriter
    {
        public sealed class Target
        {
            public ClientProfile Profile { get; }
            public string Names { get; }
            public ClientConfigurationChange Change { get; }
            internal Target(ClientProfile profile, string names, ClientConfigurationChange change) { Profile = profile; Names = names; Change = change; }
        }

        public sealed class Result
        {
            public int Saved { get; }
            public IReadOnlyList<string> Errors { get; }
            // The changes that were written, in order; each can be undone while its file is unchanged.
            public IReadOnlyList<ClientConfigurationChange> Applied { get; }
            internal Result(int saved, IReadOnlyList<string> errors, IReadOnlyList<ClientConfigurationChange> applied)
            { Saved = saved; Errors = errors; Applied = applied; }
        }

        private readonly bool remote;
        private readonly string address;
        private readonly int port;
        public IReadOnlyList<ClientProfile> Selected { get; }
        public IReadOnlyList<Target> Targets { get; }

        private ClientConfigurationWriter(IReadOnlyList<ClientProfile> selected, IReadOnlyList<Target> targets, bool remote, string address, int port)
        { Selected = selected; Targets = targets; this.remote = remote; this.address = address; this.port = port; }

        // The caller has validated the remote endpoint. A local write also validates the TIA Portal path.
        public static ClientConfigurationWriter Prepare(IReadOnlyList<ClientProfile> selected, bool remote, string address, int port, string? bundleRoot,
            string releaseKey, string tiaPath)
        {
            if (selected.Count == 0) throw new InvalidOperationException(Loc.Current["Config.SelectClientsFirst"]);
            string engine = ConfigCore.Engine(bundleRoot, releaseKey);
            if (!remote) ConfigCore.ValidateTia(tiaPath, releaseKey);
            // DeepSeek / 智谱 / Grok are brand cards over the same OpenCode file: write it once, name every brand.
            var targets = selected.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => new Target(g.First(), string.Join(" / ", g.Select(x => x.DisplayName)),
                    ClientProfiles.PrepareSave(g.First(), remote, address, port, engine, releaseKey, tiaPath))).ToList();
            return new ClientConfigurationWriter(selected, targets, remote, address, port);
        }

        public string FilesPreview => string.Join("\n\n", Targets.Select(x => x.Names + "\n" + x.Profile.Path
            + "\n" + Loc.Current.T("Pages.ClientBackupPreview", x.Profile.Path)));

        public string MigrationPreview
        {
            get
            {
                var migrations = Targets.Where(x => x.Change.RequiresMigration).Select(x => x.Profile.Path + " → " + x.Change.TargetCommand).ToArray();
                return migrations.Length == 0 ? "" : Loc.Current["Config.MigrateClientsPrompt"] + "\n" + string.Join("\n", migrations);
            }
        }

        // Call only after the user confirmed the preview. Each file is written on its own; one failure does not stop the others.
        public Result Apply(Action<string> log)
        {
            var errors = new List<string>();
            var applied = new List<ClientConfigurationChange>();
            foreach (var target in Targets)
            {
                try
                {
                    target.Change.Apply(true); applied.Add(target.Change);
                    log(Loc.Current.T("Config.ClientSaved", target.Names, target.Profile.Path));
                    if (target.Change.BackupPath != null) log(Loc.Current.T("Config.ClientBackupSaved", target.Change.BackupPath));
                }
                catch (Exception ex) { errors.Add(Loc.Current.T("Config.ClientSaveError", target.Names, ex.Message)); }
            }
            if (remote && applied.Count > 0) ConfigCore
                .AtomicJson(Path.Combine(ConfigCore.StateDirectory, "client.json"), new ServerSettings {
                    Address = address, Port = port });
            log(Loc.Current.T("Config.RestartClients", remote ? "tia-portal-vm" : "tia-portal"));
            return new Result(applied.Count, errors, applied);
        }
    }
}
