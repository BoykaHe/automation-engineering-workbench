using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Configuration
{
    public sealed class ClientConfigurationChange
    {
        private readonly byte[]? original;
        private readonly string text;
        private byte[]? writtenHash;
        // The directories Apply had to create for a new file, deepest first; Undo removes those that are empty again.
        private string[] createdDirectories = Array.Empty<string>();
        public string Path { get; }
        public bool RequiresMigration { get; }
        public string TargetCommand { get; }
        public string? BackupPath { get; private set; }
        // True when Apply creates the file; Undo then deletes it instead of restoring a backup.
        public bool CreatesFile => original == null;
        // SHA-256 (lower-case hex) of the bytes Apply wrote; null before a successful Apply and after Undo.
        public string? WrittenSha256 => writtenHash == null ? null
            : string.Concat(writtenHash.Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        internal Action? BeforeApply { get; set; }

        internal ClientConfigurationChange(string path, byte[]? original, string text, bool migration, string command)
        { Path = path; this.original = original; this.text = text; RequiresMigration = migration; TargetCommand = command; }

        public void Apply(bool confirmed)
        { Apply(confirmed, (path, value) => ConfigCore.AtomicText(path, value, null)); }

        internal void Apply(bool confirmed, Action<string, string> write)
        {
            if (original != null && !confirmed) throw new InvalidOperationException(Loc.Current["Config.MigrationConfirmationRequired"]);
            if (!string.IsNullOrEmpty(TargetCommand) && !File.Exists(TargetCommand))
                throw new FileNotFoundException(Loc.Current["Config.TargetEngineUnavailable"] + " " + TargetCommand, TargetCommand);
            if (File.Exists(Path) != (original != null) || (original != null && !File.ReadAllBytes(Path).SequenceEqual(original)))
                throw new IOException(Loc.Current["Config.ClientChangedBeforeWrite"]);
            if (original != null)
            {
                BackupPath = Path + ".bak_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ", System.Globalization.CultureInfo.InvariantCulture);
                using (var backup = new FileStream(BackupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    backup.Write(original, 0, original.Length);
            }
            if (original == null) createdDirectories = MissingDirectories(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)));
            try { BeforeApply?.Invoke(); write(Path, text); }
            catch (Exception failure)
            {
                try
                {
                    if (original == null) { if (File.Exists(Path)) File.Delete(Path); }
                    else if (BackupPath is { } backup
                        && (!File.Exists(Path) || !File.ReadAllBytes(Path).SequenceEqual(original))) File.Copy(backup, Path, true);
                }
                catch (Exception rollback)
                {
                    throw new IOException(Loc.Current.T("Config.ClientRollbackFailed", BackupPath), new AggregateException(failure, rollback));
                }
                throw;
            }
            writtenHash = Sha256(ConfigCore.TextBytes(text));
        }

        // Puts the file back as it was before Apply: writes the original bytes again (the .bak_ backup stays on disk), or deletes
        // the file Apply created together with the directories Apply created for it while they are empty. Refuses when the file no
        // longer holds exactly the bytes Apply wrote, so a later edit is never lost.
        public void Undo() { Undo((path, bytes) => ConfigCore.AtomicBytes(path, bytes, null)); }

        internal void Undo(Action<string, byte[]> write)
        {
            var written = writtenHash ?? throw new InvalidOperationException("Only an applied client configuration change can be undone.");
            if (original == null) { DeleteCreated(written); RemoveCreatedDirectories(); }
            else
            {
                // Checked immediately before the atomic replace.
                if (!File.Exists(Path) || !Sha256(File.ReadAllBytes(Path)).SequenceEqual(written)) throw ChangedSince();
                write(Path, original);
            }
            writtenHash = null;
        }

        // One handle with read and delete access and no sharing: nobody can write, rename over or delete the file while it is
        // hashed, and the delete is set on that same handle, so the file that was verified is the file that is removed.
        private void DeleteCreated(byte[] written)
        {
            if (!File.Exists(Path)) throw ChangedSince();
            const uint genericRead = 0x80000000, delete = 0x00010000, openExisting = 3;
            using var handle = CreateFile(Path, genericRead | delete, 0, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
                throw new IOException(Loc.Current.T("Config.UndoDeleteFailed", Path),
                    new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            using (var stream = new FileStream(handle, FileAccess.Read))
            using (var sha = SHA256.Create())
            {
                if (!sha.ComputeHash(stream).SequenceEqual(written)) throw ChangedSince();
                const int fileDispositionInfo = 4;
                var disposition = new FileDispositionInformation { DeleteFile = true };
                if (!SetFileInformationByHandle(handle, fileDispositionInfo, ref disposition, Marshal.SizeOf<FileDispositionInformation>()))
                    throw new IOException(Loc.Current.T("Config.UndoDeleteFailed", Path),
                        new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
        }

        private static string[] MissingDirectories(string? directory)
        {
            var missing = new System.Collections.Generic.List<string>();
            for (string? current = directory; !string.IsNullOrEmpty(current) && !Directory.Exists(current);
                current = System.IO.Path.GetDirectoryName(current)) missing.Add(current);
            return missing.ToArray();
        }

        // Deepest first. A directory that holds anything else, or is in use, stays, and so do its parents.
        private void RemoveCreatedDirectories()
        {
            foreach (string directory in createdDirectories)
            {
                try
                {
                    if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any()) break;
                    Directory.Delete(directory, false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    /* swallow(cleanup): the file is already removed; a directory that is in use or no longer empty stays */
                    break;
                }
            }
            createdDirectories = Array.Empty<string>();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileDispositionInformation { [MarshalAs(UnmanagedType.U1)] public bool DeleteFile; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref FileDispositionInformation information,
            int size);

        private IOException ChangedSince() => new IOException(Loc.Current.T("Config.UndoChangedSince", Path));

        private static byte[] Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }
    }
}
