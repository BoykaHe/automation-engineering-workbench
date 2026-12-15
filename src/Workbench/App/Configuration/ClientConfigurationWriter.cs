using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
            // Every selected card that writes this file (brand cards share one file).
            public IReadOnlyList<ClientProfile> Profiles { get; }
            public string Names { get; }
            public ClientConfigurationChange Change { get; }
            internal Target(IReadOnlyList<ClientProfile> profiles, string names, ClientConfigurationChange change)
            { Profile = profiles[0]; Profiles = profiles; Names = names; Change = change; }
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
        private readonly string clientStatePath;
        // The remote connection file (client.json) as it was before Apply replaced it (null: it did not exist) and the hash of
        // the bytes Apply wrote; the hash is null until Apply wrote the file and after Undo put it back.
        private byte[]? clientStateBefore;
        private byte[]? clientStateWritten;
        private Result? lastResult;
        // First-connect records as they were before the last Apply, by record key.
        private readonly Dictionary<string, FirstConnectStore.Record?> previousRecords = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<ClientProfile> Selected { get; }
        public IReadOnlyList<Target> Targets { get; }
        public bool Remote => remote;
        // What the last Apply could not write, one message per file; the files it did write can still be undone.
        public IReadOnlyList<string> Errors => lastResult?.Errors ?? Array.Empty<string>();
        // True while the last Apply has a change that Undo can still put back.
        public bool CanUndo => lastResult != null && (lastResult.Applied.Any(change => change.WrittenSha256 != null) || clientStateWritten != null);

        private ClientConfigurationWriter(IReadOnlyList<ClientProfile> selected, IReadOnlyList<Target> targets, bool remote, string address, int port,
            string clientStatePath)
        {
            Selected = selected; Targets = targets; this.remote = remote; this.address = address; this.port = port;
            this.clientStatePath = clientStatePath;
        }

        // The caller has validated the remote endpoint. A local write also validates the TIA Portal path.
        public static ClientConfigurationWriter Prepare(IReadOnlyList<ClientProfile> selected, bool remote, string address, int port, string? bundleRoot,
            string releaseKey, string tiaPath)
            => Prepare(selected, remote, address, port, bundleRoot, releaseKey, tiaPath, ConfigCore.StateDirectory);

        internal static ClientConfigurationWriter Prepare(IReadOnlyList<ClientProfile> selected, bool remote, string address, int port, string? bundleRoot,
            string releaseKey, string tiaPath, string stateDirectory)
        {
            if (selected.Count == 0) throw new InvalidOperationException(Loc.Current["Config.SelectClientsFirst"]);
            string engine = ConfigCore.Engine(bundleRoot, releaseKey);
            if (!remote) ConfigCore.ValidateTia(tiaPath, releaseKey);
            // DeepSeek / 智谱 / Grok are brand cards over the same OpenCode file: write it once, name every brand.
            var targets = selected.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => new Target(g.ToArray(), string.Join(" / ", g.Select(x => x.DisplayName)),
                    ClientProfiles.PrepareSave(g.First(), remote, address, port, engine, releaseKey, tiaPath))).ToList();
            return new ClientConfigurationWriter(selected, targets, remote, address, port, Path.Combine(stateDirectory, "client.json"));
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
            // Set first: when the connection file below cannot be written, the client files can still be recorded and undone.
            lastResult = new Result(applied.Count, errors, applied);
            if (remote && applied.Count > 0)
            {
                try
                {
                    byte[]? before = File.Exists(clientStatePath) ? File.ReadAllBytes(clientStatePath) : null;
                    ConfigCore.AtomicJson(clientStatePath, new ServerSettings { Address = address, Port = port });
                    clientStateBefore = before;
                    clientStateWritten = Sha256(File.ReadAllBytes(clientStatePath));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { errors.Add(Loc.Current.T("Config.ClientConnectionSaveError", clientStatePath, ex.Message)); }
            }
            log(Loc.Current.T("Config.RestartClients", remote ? "tia-portal-vm" : "tia-portal"));
            return lastResult;
        }

        // Records the first-connect evidence (ADR 0053) of every card whose file the last Apply wrote, after Apply and again after
        // Undo, which puts back the record of an earlier write. Cards over the same client and file share one record.
        public void Record(FirstConnectStore store, DateTimeOffset now)
        {
            if (lastResult == null) return;
            foreach (var target in Targets.Where(target => lastResult.Applied.Contains(target.Change)))
                foreach (var profile in target.Profiles.DistinctBy(FirstConnectStore.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string key = FirstConnectStore.Key(profile);
                    if (target.Change.WrittenSha256 == null && previousRecords.Remove(key, out var previous))
                        store.Restore(profile, target.Change, previous, now);
                    else if (target.Change.WrittenSha256 != null && !previousRecords.ContainsKey(key))
                    {
                        previousRecords[key] = store.Load().GetValueOrDefault(key);
                        store.RecordWrite(profile, target.Change, now);
                    }
                }
        }

        // Puts back every file the last Apply wrote and the remote connection file, each on its own and only while it still holds
        // exactly the bytes Apply wrote. Returns one message per file that was not put back.
        public IReadOnlyList<string> Undo()
        {
            if (lastResult == null) throw new InvalidOperationException("Only an applied client configuration write can be undone.");
            var errors = new List<string>();
            foreach (var change in lastResult.Applied.Reverse().Where(change => change.WrittenSha256 != null))
            {
                try { change.Undo(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
            }
            if (clientStateWritten is { } written)
            {
                try
                {
                    if (!File.Exists(clientStatePath) || !Sha256(File.ReadAllBytes(clientStatePath)).SequenceEqual(written))
                        throw new IOException(Loc.Current.T("Config.UndoChangedSince", clientStatePath));
                    if (clientStateBefore == null) File.Delete(clientStatePath);
                    else ConfigCore.AtomicBytes(clientStatePath, clientStateBefore, null);
                    clientStateWritten = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
            }
            return errors;
        }

        private static byte[] Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }
    }
}
