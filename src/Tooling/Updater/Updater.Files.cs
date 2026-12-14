#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TiaMcp.Versioning;
using TiaMcp.Core.Security;

namespace TiaMcp.Updater
{
    public static partial class UpdateRunner
    {

        private static Dictionary<string, string> InstalledInventory(string root)
        {
            var inventory = new Dictionary<string, string>(StringComparer.Ordinal);
            string record = Combine(root, "manifest/release-file-hashes.json");
            if (ExistsFile(record))
            {
                var hashes = ReadJson<InventoryFileList>(record);
                if (hashes != null && hashes.Files != null) foreach (KeyValuePair<string, string> item in hashes.Files) inventory[item.Key] = item.Value;
                inventory["manifest/release-file-hashes.json"] = HashFile(record);
                return inventory;
            }
            foreach (string name in new[] { "release-build.json", "multi-version-build.json", "configurator-build.json" })
            {
                string path = Combine(root, "manifest/" + name);
                if (!ExistsFile(path)) continue;
                var manifest = ReadJson<InventoryRecord>(path) ?? throw new InvalidDataException("Missing build inventory in " + path);
                foreach (InventoryRecord row in (manifest.RuntimeFiles ?? new List<InventoryRecord>()).Concat(manifest.Files ?? new List<InventoryRecord>()))
                    if (row?.Path is { Length: > 0 } file && row.Sha256 is { Length: > 0 } hash) inventory[file] = hash;
                // The record itself is owned too. A retired build record must be
                // removable after its older runtime inventory has been consumed.
                inventory["manifest/" + name] = HashFile(path);
            }
            return inventory;
        }

        private static void SwitchPackage(string root, DeliveryManifest installed, string package, DeliveryRules rules, string[] verified,
                Dictionary<string, string> newFiles, UpdaterOptions options, Action<string> say)
        {
            string previousRoot = Combine(root, ".previous");
            bool createdPreviousRoot = !DirectoryExists(previousRoot);
            using var active = LockSwitch(root);
            RequireUnchanged(root, installed);
            string backup = SwitchStaged(root, installed, null, stagedNew =>
            {
                CopyPackage(package, stagedNew, verified, options.BeforeDeployFile);
                VerifyPackage(stagedNew, rules, newFiles);
                var oldFiles = InstalledInventory(root);
                var removable = oldFiles.Where(file => Matches(file.Key, rules.LegacyCleanup)
                    || file.Key.StartsWith("runtime/", StringComparison.Ordinal) || file.Key.StartsWith("manifest/", StringComparison.Ordinal))
                    .ToDictionary(file => file.Key, file => file.Value, StringComparer.OrdinalIgnoreCase);
                return (StageUnits(root, stagedNew, newFiles.Keys, oldFiles.Keys, new[] { removable }, say), newFiles);
            }, now => UpdaterText.Bilingual("UpdateDone", "DONE") + ": " + installed.Release + " -> " + now.Release + "; -Rollback restores "
                + installed.Package + ".", options, say, null, () =>
            {
                if (!createdPreviousRoot) return;
                active.Dispose();
                if (GetEntries(previousRoot).Length == 0) Directory.Delete(Prefix(previousRoot), false);
            });
            CleanCommittedSwitch(root, backup, null, say);
        }

        private static void RequireUnchanged(string root, DeliveryManifest installed)
        {
            if ((HasSwitchJournal(root) && !ReadSwitchJournal(root).Committed) || ReadJson<DeliveryManifest>(DeliveryFilePath(root))?.Package != installed
                    .Package)
                throw new IOException("The installation changed during staging. Run the updater again.");
        }

        // The one journaled switch that updates and rollbacks share. The caller holds LockSwitch. The installed version's units
        // move to .previous/<installed package>; stage fills .staged/new and returns the units and the delivery files it staged.
        // The backup gets two records: the receipt of the staged delivery files and the listed files the user had changed or deleted.
        private static string SwitchStaged(string root, DeliveryManifest installed, string? operation,
            Func<string, (List<SwitchUnit> Units, Dictionary<string, string> Delivered)> stageFiles, Func<DeliveryManifest, string> done,
            UpdaterOptions options, Action<string> say, string? restoredBackup = null, Action? afterUndo = null)
        {
            string package = Present(installed.Package, "delivery package");
            string stage = CheckedPath(root, ".staged");
            string stagedNew = Combine(stage, "new");
            string backup = CheckedPath(root, ".previous/" + package);
            string receipt = CheckedPath(root, ".previous/" + package + ".update-receipt.json");
            string changedRecord = CheckedPath(root, ".previous/" + package + ChangedFilesSuffix);
            // Reuse only a fresh payload. Unrelated debris from committed cleanup can remain until cleanup is retried.
            RemoveTree(stagedNew, clearReadOnly: true);
            RemoveTree(Combine(stage, "switch.json.tmp"), clearReadOnly: true);
            SwitchJournal? journal = null;
            try
            {
                var (units, delivered) = stageFiles(stagedNew);
                var changed = ListedChanges(root);
                StageRecoveryUpdater(stage);
                say(UpdaterText.Bilingual("Backup", "backing up install") + ": " + backup);
                RemoveTree(backup, clearReadOnly: true);
                RetryLocked(() => File.Delete(Prefix(receipt)));
                RetryLocked(() => File.Delete(Prefix(changedRecord)));
                var plan = new SwitchJournal { Package = package, Units = units, Operation = operation, RestoredBackup = restoredBackup };
                WriteSwitchJournal(root, plan);
                journal = plan;
                CreateDirectory(backup);
                WriteJson(receipt, delivered);
                WriteJson(changedRecord, changed);

                say(UpdaterText.Bilingual("SwitchUnits", "switching verified delivery files and directories"));
                SwitchUnits(root, backup, stagedNew, units, options.BeforeSwitchStep);
                RetryLocked(() => Directory.SetLastWriteTimeUtc(Prefix(backup), DateTime.UtcNow));
                var now = ReadJson<DeliveryManifest>(DeliveryFilePath(root)) ?? throw new InvalidDataException("Missing installed delivery manifest.");
                say(done(now));
                journal.Committed = true;
                WriteSwitchJournal(root, journal);
            }
            catch when (!options.SimulateSwitchCrashForTest)
            {
                if (journal != null) UndoRenames(root, journal, backup);
                try
                {
                    if (journal != null) DiscardUndoneBackup(backup, say);
                    CleanStage(stage);
                    afterUndo?.Invoke();
                }
                catch (Exception cleanup) when (cleanup is IOException || cleanup is UnauthorizedAccessException)
                { say(UpdaterText.Bilingual("SwitchCleanup", "could not finish switch cleanup") + ": " + cleanup.Message); }
                throw;
            }
            return backup;
        }

        private static void StageRecoveryUpdater(string stage)
        {
            string source = typeof(UpdateRunner).Assembly.Location;
            string image = CheckedPath(stage, "TiaMcp.Updater.exe");
            string config = CheckedPath(stage, "TiaMcp.Updater.exe.config");
            // Cleanup may have left an identical recovery executable open for reading.
            if (ExistsFile(image) && HashFile(image) == HashFile(source) && ExistsFile(config) == ExistsFile(source + ".config")
                && (!ExistsFile(config) || HashFile(config) == HashFile(source + ".config"))) return;
            RemoveTree(image, clearReadOnly: true);
            RemoveTree(config, clearReadOnly: true);
            UpdaterFileStaging.CopyTo(source, stage, "TiaMcp.Updater.exe");
        }

        // A committed rollback names the backup it restored: that copy of the installed version goes first and never counts as a kept
        // backup, so recovery after a crash keeps the same backups as an uninterrupted run.
        private static void CleanCommittedSwitch(string root, string backup, string? restoredBackup, Action<string> say)
        {
            string previous = Combine(root, ".previous");
            string stage = Combine(root, ".staged");
            string? restored = restoredBackup == null ? null : CheckedPath(previous, restoredBackup);
            if (restored != null && DirectoryExists(restored)) WarnOnCleanupFailure(restored, say, () => RemoveBackup(restored));
            WarnOnCleanupFailure(previous, say, () => PruneBackups(previous, backup, restored, say));
            WarnOnCleanupFailure(stage, say, () => CleanStage(stage));
        }

        private static void WarnOnCleanupFailure(string path, Action<string> say, Action cleanup)
        {
            try { cleanup(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                say(UpdaterText.Bilingual("CommittedCleanupWarning", "warning: update committed, cleanup incomplete") + " — " + path + ": " + error.Message);
            }
        }

        private static void SwitchUnits(string root, string backup, string stagedNew, List<SwitchUnit> units, Action<string>? beforeStep)
        {
            foreach (var unit in units)
            {
                string name = Present(unit.Name, "switch unit name");
                string live = Combine(root, name);
                if (unit.HadOld)
                {
                    MoveUnit(live, Combine(backup, name), () => beforeStep?.Invoke("out:" + name));
                }
                if (unit.HasNew)
                {
                    MoveUnit(Combine(stagedNew, name), live, () => beforeStep?.Invoke("in:" + name));
                }
            }
        }

        // Units are the top-level names of the staged delivery and of the installed files. A live file outside the staged delivery is
        // carried into .staged/new unless a removable record lists it with its current hash; a modified listed file is carried and reported.
        // With keepChangedUserFiles, an unlisted live file that differs from its staged copy replaces that copy and is reported too.
        private static List<SwitchUnit> StageUnits(string root, string stagedNew, ICollection<string> stagedFiles, IEnumerable<string> installedFiles,
            IReadOnlyList<Dictionary<string, string>> removable, Action<string> say, bool keepChangedUserFiles = false)
        {
            var delivered = new HashSet<string>(stagedFiles, StringComparer.OrdinalIgnoreCase);
            var names = stagedFiles.Concat(installedFiles).Where(path => !IsProtectedRoot(path))
                .Select(path => path.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name.Equals("TiaOpenness.exe", StringComparison.OrdinalIgnoreCase) ? 2 :
                    name.Equals("runtime", StringComparison.OrdinalIgnoreCase) ? 1 : 0).ThenBy(name => name, StringComparer.Ordinal);
            var units = new List<SwitchUnit>();
            foreach (string name in names)
            {
                string live = OwnedPath(root, name);
                bool hadOld = ExistsAny(live);
                if (hadOld) Carry(live);
                units.Add(new SwitchUnit { Name = name, HadOld = hadOld, HasNew = ExistsAny(Combine(stagedNew, name)) });
            }
            return units;

            void Carry(string path)
            {
                string relative = RelativeTo(root, path);
                if ((File.GetAttributes(Prefix(path)) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("The install contains a symbolic link or junction that the updater does not move: "
                        + NormalizeForCompare(path) + ". Replace it with an ordinary file or folder and run the updater again; nothing was changed.");
                if (DirectoryExists(path))
                {
                    string[] entries = GetEntries(path);
                    if (entries.Length == 0) CreateDirectory(Combine(stagedNew, relative));
                    foreach (string entry in entries) Carry(entry);
                    return;
                }
                var listed = removable.Select(record => record.TryGetValue(relative, out var hash) ? hash : null).OfType<string>().ToArray();
                string target = Combine(stagedNew, relative);
                if (delivered.Contains(relative))
                {
                    if (!keepChangedUserFiles || listed.Length > 0 || DirectoryExists(target) || HashFile(path) == HashFile(target)) return;
                    say(UpdaterText.Bilingual("PreserveModified", "preserving modified file") + ": " + relative);
                    File.SetAttributes(Prefix(target), File.GetAttributes(Prefix(target)) & ~FileAttributes.ReadOnly);
                    RetryLocked(() => File.Copy(Prefix(path), Prefix(target), true));
                    return;
                }
                if (listed.Length > 0)
                {
                    string actual = HashFile(path);
                    if (listed.Any(hash => string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase))) return;
                    say(UpdaterText.Bilingual("PreserveModified", "preserving modified file") + ": " + relative);
                }
                CreateDirectory(Path.GetDirectoryName(target));
                RetryLocked(() => File.Copy(Prefix(path), Prefix(target), false));
            }
        }

        private static FileStream LockSwitch(string root)
        {
            // A second updater must not undo a live switch. Windows releases this handle even on process exit.
            string path = CheckedPath(root, ".previous/switch in progress.lock");
            CreateDirectory(Path.GetDirectoryName(path));
            return new FileStream(Prefix(path), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        private static void WriteSwitchJournal(string root, SwitchJournal journal)
        {
            string path = Combine(root, SwitchJournalPath);
            string temporary = path + ".tmp";
            using (var output = new FileStream(Prefix(temporary), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer(typeof(SwitchJournal)).WriteObject(output, journal);
                output.Flush(true);
            }
            if (ExistsFile(path)) RetryLocked(() => File.Replace(Prefix(temporary), Prefix(path), null));
            else RetryLocked(() => File.Move(Prefix(temporary), Prefix(path)));
        }

        private static SwitchJournal ReadSwitchJournal(string root)
        {
            string path = CheckedPath(root, SwitchJournalPath);
            using var input = RetryLocked(() => File.OpenRead(Prefix(path)));
            var header = (SwitchJournalFormat?)JsonSerializer(typeof(SwitchJournalFormat)).ReadObject(input);
            if (header?.FormatVersion != SwitchJournalFormat.Current)
                throw new InvalidDataException("Unsupported switch journal formatVersion " + (header?.FormatVersion ?? 0) + " in " + path);
            input.Position = 0;
            var journal = (SwitchJournal?)JsonSerializer(typeof(SwitchJournal)).ReadObject(input);
            if (journal == null || !IsSafePackageName(journal.Package) || journal.Units == null)
                throw new InvalidDataException("Invalid update switch journal: " + path);
            return journal;
        }

        internal static void RecoverInterruptedSwitch(string root, Action<string> say)
        {
            if (!HasSwitchJournal(root)) return;
            if (IsSourceCheckout(root)) throw new InvalidOperationException("The updater only recovers an installed delivery.");
            using var active = LockSwitch(root);
            if (!HasSwitchJournal(root)) return;
            var journal = ReadSwitchJournal(root);
            string backup = CheckedPath(root, ".previous/" + journal.Package);
            if (journal.Committed)
            {
                if (journal.RestoredBackup != null && (!IsSafePackageName(journal.RestoredBackup) || IsDeletingBackup(journal.RestoredBackup)
                        || string.Equals(journal.RestoredBackup, journal.Package, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Invalid restored backup in " + SwitchJournalPath);
                CleanCommittedSwitch(root, backup, journal.RestoredBackup, say);
                return;
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var unit in Present(journal.Units, "switch journal units"))
            {
                if (unit?.Name is not { } name || !IsSafeRelativePath(name) || name.Contains("/") || IsProtectedRoot(name) || !names.Add(name))
                    throw new InvalidDataException("Invalid unit in " + SwitchJournalPath);
                OwnedPath(root, name);
                CheckedPath(root, ".staged/new/" + name);
                CheckedPath(root, ".previous/" + journal.Package + "/" + name);
            }
            UndoRenames(root, journal, backup);
            DiscardUndoneBackup(backup, say);
            CleanStage(Combine(root, ".staged"));
        }

        private static void UndoRenames(string root, SwitchJournal journal, string backup)
        {
            try
            {
                // Each rename consumes its source. These same tests still work after an interrupted undo.
                foreach (var unit in Present(journal.Units, "switch journal units").AsEnumerable().Reverse())
                {
                    string name = Present(unit.Name, "switch unit name");
                    string live = Combine(root, name);
                    string old = Combine(backup, name);
                    string staged = Combine(root, ".staged/new/" + name);
                    bool movedOut = unit.HadOld && ExistsAny(old);
                    if (unit.HasNew && (!unit.HadOld || movedOut) && !ExistsAny(staged) && ExistsAny(live))
                        MoveUnit(live, staged);
                    if (movedOut) MoveUnit(old, live);
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("Update failed and rollback also failed: " + error.Message, error);
            }
        }

        private static void DiscardUndoneBackup(string backup, Action<string> say)
        {
            if (DirectoryExists(backup)) RetryLocked(() => Directory.Delete(Prefix(backup), false));
            RetryLocked(() => File.Delete(Prefix(backup + ".update-receipt.json")));
            RetryLocked(() => File.Delete(Prefix(backup + ChangedFilesSuffix)));
            say(UpdaterText.Bilingual("InterruptedRollback", "interrupted replacement rolled back from") + " " + backup);
        }

        private static void MoveUnit(string from, string to, Action? beforeAttempt = null)
        {
            try
            {
                RetryLocked(() =>
                {
                    beforeAttempt?.Invoke();
                    if (DirectoryExists(from)) Directory.Move(Prefix(from), Prefix(to));
                    else File.Move(Prefix(from), Prefix(to));
                    return true;
                }, unitRename: true);
            }
            catch (IOException error) when (error.Message.IndexOf(Path.GetFileName(from), StringComparison.OrdinalIgnoreCase) < 0)
            {
                throw new IOException("Could not rename " + from + " to " + to + ": " + error.Message, error);
            }
        }

        private static void CleanStage(string stage)
        {
            if (!DirectoryExists(stage)) return;
            // Keep the journal until cleanup can no longer affect the recovered installation.
            foreach (string name in new[] { "new", "TiaMcp.Updater.exe", "TiaMcp.Updater.exe.config", "switch.json.tmp" })
                RemoveTree(Combine(stage, name), clearReadOnly: true);
            RetryLocked(() => File.Delete(Prefix(Combine(stage, "switch.json"))));
            RetryLocked(() => Directory.Delete(Prefix(stage), false));
        }

        private static T RetryLocked<T>(Func<T> operation, bool unitRename = false)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return operation(); }
                catch (IOException ex) when (attempt < 5 && ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33))
                { Thread.Sleep(200); }
                catch (Exception ex) when (unitRename && attempt < 5 &&
                    (ex is UnauthorizedAccessException || (ex is IOException && (ex.HResult & 0xffff) == 5)))
                { Thread.Sleep(500 * attempt); }
            }
        }

        internal static void RetryLocked(Action operation)
        {
            RetryLocked(() => { operation(); return true; });
        }

        private static int Rollback(string root, DeliveryManifest installed, string previousRoot, UpdaterOptions options, Action<string> say, Func<string,
                IList<string>>? runningProcesses)
        {
            if (!DirectoryExists(previousRoot)) throw new InvalidOperationException("Nothing to roll back to (.previous is missing).");
            using (LockSwitch(root))
            {
                string[] backups = GetDirectories(previousRoot).Where(directory => !IsDeletingBackup(Path.GetFileName(directory)))
                    .OrderByDescending(Directory.GetLastWriteTimeUtc).ToArray();
                if (backups.Length == 0) throw new InvalidOperationException("Nothing to roll back to (.previous is empty).");
                string backup = backups[0];
                var prior = ReadJson<DeliveryManifest>(DeliveryFilePath(backup));
                if (prior == null) throw new InvalidOperationException("Backup has no manifest/delivery.json: " + backup);
                RequireStopped(root, runningProcesses);
                RequireUnchanged(root, installed);
                say(UpdaterText.Bilingual("RollingBack", "rolling back") + ": " + installed.Release + " -> " + prior.Release + " from " + backup);
                SwitchToBackup(root, installed, backup, options, say);
            }
            Relaunch(root, options, say);
            return 0;
        }

        // The update's journaled switch, staged from a backup. The replaced version becomes the newest backup, so a second rollback
        // rolls forward.
        private static void SwitchToBackup(string root, DeliveryManifest installed, string backup, UpdaterOptions options, Action<string> say)
        {
            var expected = RequireIntactBackup(backup, say);
            // Read the ownership records before the switch replaces the receipt of a backup named like the installed package.
            var receipt = IgnoreCase(ReadReceipt(backup + ".update-receipt.json"));
            var inventory = IgnoreCase(InstalledInventory(root));
            // A forced reinstall leaves a backup named like the installed package; the switch needs that name for the installed version.
            string replaced = CheckedPath(root, ".previous/" + installed.Package);
            string? setAside = null;
            if (string.Equals(NormalizeForCompare(backup), NormalizeForCompare(replaced), StringComparison.OrdinalIgnoreCase))
            {
                setAside = CheckedPath(root, ".previous/" + installed.Package + ".rollback-" + Guid.NewGuid().ToString("N"));
                MoveBackup(backup, setAside);
                backup = setAside;
            }
            string restored = backup;
            string current = SwitchStaged(root, installed, "rollback", stagedNew =>
            {
                var (files, directories) = StageBackup(restored, stagedNew, expected, options.BeforeDeployFile);
                var units = StageUnits(root, stagedNew, files.Keys.Concat(directories).ToList(), inventory.Keys.Concat(receipt.Keys),
                    new[] { inventory, receipt }, say, keepChangedUserFiles: true);
                return (units, files);
            }, now => UpdaterText.Bilingual("RollbackDone", "DONE") + ": installed version is now " + now.Release + "; -Rollback restores "
                + installed.Package + ".", options, say, Path.GetFileName(restored), () =>
            {
                if (setAside != null) MoveBackup(setAside, replaced);
            });
            // The restored backup is only an older copy of the installed version now.
            CleanCommittedSwitch(root, current, Path.GetFileName(restored), say);
        }

        // Every file that the backup's manifest/release-file-hashes.json lists must be in the backup with that hash, unless the switch
        // that made the backup recorded it as changed or deleted by the user. A backup made by a 4.0-4.4 updater has no such record:
        // there a changed file is accepted with a warning and only a missing one refuses. Returns the hash each listed file must have.
        private static Dictionary<string, string> RequireIntactBackup(string backup, Action<string> say)
        {
            var listed = ReadListedFiles(backup);
            var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (listed == null) return expected;
            bool hasRecord = ExistsFile(backup + ChangedFilesSuffix);
            var recorded = ReadChangedFiles(backup + ChangedFilesSuffix);
            var refused = new List<string>();
            foreach (var change in ListedChanges(backup))
            {
                if (recorded.TryGetValue(change.Key, out var hash) && string.Equals(hash, change.Value, StringComparison.OrdinalIgnoreCase)) continue;
                if (!hasRecord && change.Value.Length > 0)
                {
                    say(UpdaterText.Bilingual("BackupFileDiffers", "differs from the release: changed by the user before the update, or damaged") + ": "
                        + change.Key);
                    recorded[change.Key] = change.Value;
                    continue;
                }
                refused.Add(change.Key + (change.Value.Length == 0 ? " (missing)" : " (hash differs)"));
            }
            if (refused.Count > 0)
                throw new InvalidDataException(UpdaterText.Bilingual("BackupDamaged", "the backup does not match its hash list; nothing was changed") + ": "
                    + backup + ": " + string.Join(", ", refused.Take(20)) + (refused.Count > 20 ? ", +" + (refused.Count - 20) : ""));
            foreach (var file in listed)
                if (IsListedBackupPath(file.Key))
                    expected[file.Key] = recorded.TryGetValue(file.Key, out var changed) ? changed : file.Value;
            return expected;
        }

        private const string ChangedFilesSuffix = ".changed-files.json";

        private static Dictionary<string, string>? ReadListedFiles(string tree)
        {
            string record = Combine(tree, "manifest/release-file-hashes.json");
            if (!ExistsFile(record)) return null;
            return ReadJson<InventoryFileList>(record)?.Files ?? throw new InvalidDataException("No delivery hash inventory in " + record);
        }

        private static bool IsListedBackupPath(string relative) => IsSafeRelativePath(relative) && !IsProtectedRoot(relative);

        // Listed files whose bytes differ from manifest/release-file-hashes.json, with their current hash ("" when the file is missing).
        private static Dictionary<string, string> ListedChanges(string tree)
        {
            var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in ReadListedFiles(tree) ?? new Dictionary<string, string>())
            {
                if (!IsListedBackupPath(file.Key)) continue;
                string path = Combine(tree, file.Key);
                string actual = ExistsFile(path) ? HashFile(path) : "";
                if (!string.Equals(actual, file.Value, StringComparison.OrdinalIgnoreCase)) changes[file.Key] = actual;
            }
            return changes;
        }

        private static Dictionary<string, string> ReadChangedFiles(string path) =>
            IgnoreCase(ExistsFile(path) ? ReadJson<Dictionary<string, string>>(path) ?? new Dictionary<string, string>() : new Dictionary<string, string>());

        private static Dictionary<string, string> IgnoreCase(Dictionary<string, string> files)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files) result[file.Key] = file.Value;
            return result;
        }

        private static void MoveBackup(string from, string to)
        {
            MoveUnit(from, to);
            foreach (string record in new[] { ".update-receipt.json", ChangedFilesSuffix })
                if (ExistsFile(from + record)) MoveUnit(from + record, to + record);
        }

        // Copy, never move: undoing an interrupted switch deletes .staged/new, which must not hold the only copy of the backup.
        private static (Dictionary<string, string> Files, List<string> Directories) StageBackup(string backup, string stagedNew,
            Dictionary<string, string> expected, Action<string>? beforeFile)
        {
            var directories = new List<string>();
            foreach (string directory in GetDirectoriesRecursive(backup))
            {
                string relative = RelativeTo(backup, directory);
                if (IsProtectedRoot(relative) || (File.GetAttributes(Prefix(directory)) & FileAttributes.ReparsePoint) != 0) continue;
                CreateDirectory(CheckedPath(stagedNew, relative));
                directories.Add(relative);
            }
            var staged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in GetFilesRecursive(backup))
            {
                string relative = RelativeTo(backup, file);
                if (IsProtectedRoot(relative) || relative.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                if ((File.GetAttributes(Prefix(file)) & FileAttributes.ReparsePoint) != 0) continue;
                string target = CheckedPath(stagedNew, relative);
                CreateDirectory(Path.GetDirectoryName(target));
                RetryLocked(() => File.Copy(Prefix(file), Prefix(target), false));
                RetryLocked(() => File.SetLastWriteTimeUtc(Prefix(target), File.GetLastWriteTimeUtc(Prefix(file))));
                if (beforeFile != null) RetryLocked(() => beforeFile(relative));
                string hash = HashFile(target);
                if (expected.TryGetValue(relative, out var listed) && !string.Equals(hash, listed, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Staged rollback file verification failed: " + relative);
                staged[relative] = hash;
            }
            return (staged, directories);
        }

        private static void CopyPackage(string package, string root, IEnumerable<string> verified, Action<string>? beforeFile)
        {
            foreach (string relative in verified)
            {
                string file = Combine(package, relative);
                if (IsProtectedRoot(relative)) continue;
                string target = OwnedPath(root, relative);
                CreateDirectory(Path.GetDirectoryName(target));
                RetryLocked(() => File.Copy(Prefix(file), Prefix(target), true));
                if (beforeFile != null) RetryLocked(() => beforeFile(relative));
            }
        }

        private static string OwnedPath(string root, string relative)
        {
            if (!IsSafeRelativePath(relative) || IsProtectedRoot(relative))
                throw new InvalidOperationException("Unsafe or protected package path: " + relative);
            return CheckedPath(root, relative);
        }

        private static string CheckedPath(string root, string relative)
        {
            string boundary = NormalizeForCompare(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string path = Combine(root, relative);
            if (!PathContainment.IsWithin(NormalizeForCompare(path), boundary, allowRoot: false, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Package path leaves install root: " + relative);
            for (string? probe = path; probe != null && IsWithin(probe, NormalizeForCompare(root)); probe = Path.GetDirectoryName(probe))
                if (ExistsAny(probe) && (File.GetAttributes(Prefix(probe)) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Reparse point in package path: " + relative);
            return path;
        }
        private static string[] GetFilesRecursive(string root)
        {
            var files = new List<string>();
            var pending = new Stack<string>(); pending.Push(root);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                foreach (string dir in GetDirectories(current))
                {
                    if ((File.GetAttributes(Prefix(dir)) & FileAttributes.ReparsePoint) == 0) pending.Push(dir);
                }
                files.AddRange(GetFiles(current));
            }
            return files.ToArray();
        }
    }

    internal static class UpdaterFileStaging
    {
        internal static string CopyTo(string source, string directory, string? fileName = null)
        {
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, fileName ?? Path.GetFileName(source));
            UpdateRunner.RetryLocked(() => File.Copy(source, target, true));
            string config = source + ".config";
            if (File.Exists(config)) UpdateRunner.RetryLocked(() => File.Copy(config, target + ".config", true));
            return target;
        }
    }
}
