using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FL.LigArchivar.Api.Services;

// Keep operations relative to open directory handles. Checking a path for symlinks and
// subsequently opening it by name would allow an ancestor to change between the two.
internal sealed class RawArchiveDirectory(SafeFileHandle handle, bool exclusive) : IDisposable
{
    public const string ProvenanceDirectory = ".ligarchivar-raw-provenance";
    private const int CurrentDirectory = -100;
    private static readonly int DirectoryFlag = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x4000 : 0x10000;
    private static readonly int NoFollow = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;
    private const int CloseOnExec = 0x80000;
    private const int PathOnly = 0x200000;
    private const int AtEmptyPath = 0x1000;
    private const uint BasicStats = 0x7ff;
    private const uint BirthTime = 0x800;
    private const uint MountId = 0x1000;

    private int Descriptor => handle.DangerousGetHandle().ToInt32();
    public string OpenPath => $"/proc/{Environment.ProcessId}/fd/{Descriptor}";
    public RawFileIdentity Identity => Inspect(handle);
    public bool CanRemoveOriginal => exclusive;

    public static RawArchiveDirectory Open(string path, bool requestExclusive)
    {
        var uid = geteuid();
        var current = OpenHandle(CurrentDirectory, "/", DirectoryFlag | NoFollow | CloseOnExec);
        var exclusive = requestExclusive && uid != 0 && IsExclusiveDirectory(Inspect(current), uid);
        try
        {
            foreach (var segment in Path.GetFullPath(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenHandle(current.DangerousGetHandle().ToInt32(), segment,
                    DirectoryFlag | NoFollow | CloseOnExec);
                current.Dispose();
                current = next;
                exclusive = exclusive && IsExclusiveDirectory(Inspect(current), uid);
            }
            return new RawArchiveDirectory(current, exclusive && IsLocalMount(Inspect(current).Mount));
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    public RawArchiveDirectory CreateWorkspace(string name)
    {
        if (mkdirat(Descriptor, name, 0x1c0) != 0) // 0700, even with a permissive umask
            throw Failure("Temporäres Verzeichnis konnte nicht erstellt werden.");
        return OpenWorkspace(name);
    }

    public RawArchiveDirectory OpenDirectory(string name) =>
        new(OpenHandle(Descriptor, name, DirectoryFlag | NoFollow | CloseOnExec), false);

    public RawArchiveDirectory OpenWorkspace(string name)
    {
        var directory = OpenDirectory(name);
        var identity = directory.Identity;
        if (identity.Owner == geteuid() && (identity.Mode & 0x3f) == 0 && identity.Mount == Identity.Mount)
            return directory;
        directory.Dispose();
        throw new IOException("Das temporäre Verzeichnis ist nicht privat oder liegt auf einem anderen Dateisystem.");
    }

    public bool HasDngPathProtection(string name)
    {
        if (Find(ProvenanceDirectory) is null)
            return false;
        using var protection = OpenWorkspace(ProvenanceDirectory);
        return protection.FindReceipt(name) is not null;
    }

    public void ProtectDngPath(string name, Action<string> register)
    {
        using var protection = Find(ProvenanceDirectory) is null
            ? CreateWorkspace(ProvenanceDirectory) : OpenWorkspace(ProvenanceDirectory);
        var existing = protection.FindReceipt(name);
        if (existing is null)
        {
            // A file name is installed atomically. The database row must commit first
            // so that power loss cannot leave a receipt missing from the correct store.
            var receiptName = $"{DngPathKey(name)}.{Guid.NewGuid():N}";
            register(receiptName);
            using var created = new FileStream(Path.Combine(protection.OpenPath, receiptName), FileMode.CreateNew,
                FileAccess.Write, FileShare.None);
            SyncFile(created);
        }
        else
        {
            using var receipt = protection.OpenRegularFile(existing, out _);
            SyncFile(receipt);
        }
        protection.Flush();
        Flush();
    }

    private string? FindReceipt(string name) =>
        Directory.EnumerateFileSystemEntries(OpenPath, $"{DngPathKey(name)}.*")
            .Select(Path.GetFileName).FirstOrDefault();

    private static string DngPathKey(string name) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())));

    public RawFileIdentity? Find(string name)
    {
        var fd = openat(Descriptor, name, PathOnly | NoFollow | CloseOnExec);
        if (fd < 0 && Marshal.GetLastPInvokeError() == 2) // ENOENT
            return null;
        using var entry = TakeHandle(fd);
        return Inspect(entry);
    }

    public FileStream OpenRegularFile(string name, out RawFileIdentity identity)
    {
        using var entry = OpenHandle(Descriptor, name, PathOnly | NoFollow | CloseOnExec);
        identity = Inspect(entry);
        if (!identity.IsRegular)
            throw new IOException("Die Quelle ist keine reguläre Datei.");
        return new FileStream($"/proc/self/fd/{entry.DangerousGetHandle()}", FileMode.Open,
            FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024);
    }

    public async Task<RawFileSnapshot> SnapshotAsync(string name, CancellationToken cancellationToken,
        Stream? copy = null)
    {
        using var file = OpenRegularFile(name, out var identity);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = await file.ReadAsync(buffer, cancellationToken)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            if (copy is not null)
                await copy.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        if (identity != Inspect(file.SafeFileHandle) || identity != Find(name))
            throw new IOException("Die Datei hat sich während der Prüfung geändert.");
        return new RawFileSnapshot(identity, Convert.ToHexString(sha.GetHashAndReset()));
    }

    public void Publish(RawArchiveDirectory workspace, string temporaryName, string target)
    {
        workspace.MoveFileTo(temporaryName, this, target);
        Flush();
        workspace.Flush();
    }

    public void MoveFileTo(string name, RawArchiveDirectory destination, string target) =>
        MoveEntryTo(name, destination, target, "Die Datei konnte nicht ohne Überschreiben verschoben werden.");

    public void RenameDirectory(string name, string target) =>
        MoveEntryTo(name, this, target, "Der Ordner konnte nicht ohne Überschreiben umbenannt werden.");

    private void MoveEntryTo(string name, RawArchiveDirectory destination, string target, string errorMessage)
    {
        // RENAME_NOREPLACE: no fallback to copy, overwrite or a check-then-rename.
        if (renameat2(Descriptor, name, destination.Descriptor, target, 1) != 0)
            throw Failure(errorMessage);
    }

    public string? GetTargetConflict(string target, string? except = null) =>
        TargetOccupants(target).FirstOrDefault(name => name != except);

    public int CountTargetOccupants(string target) => TargetOccupants(target).Count();

    private IEnumerable<string?> TargetOccupants(string target) =>
        Directory.EnumerateFileSystemEntries(OpenPath).Select(Path.GetFileName)
            .Where(name => string.Equals(name, target, StringComparison.OrdinalIgnoreCase));

    public bool CanRemove(RawFileIdentity source) =>
        CanRemoveOriginal && source.IsRegular && source.Owner == geteuid()
        && (source.Mode & 0x12) == 0 && source.Links == 1 && source.Mount == Identity.Mount;

    public static void SetModifiedTime(FileStream file, RawFileIdentity source)
    {
        Timespec[] times = [new(0, 0x3ffffffe), new(source.ModifiedSeconds, source.ModifiedNanoseconds)]; // UTIME_OMIT
        if (futimens(file.SafeFileHandle.DangerousGetHandle().ToInt32(), times) != 0)
            throw Failure("Der Änderungszeitpunkt des RAW konnte nicht übernommen werden.");
    }

    public static void SyncFile(FileStream file)
    {
        if (fsync(file.SafeFileHandle.DangerousGetHandle().ToInt32()) != 0)
            throw Failure("Die Datei konnte nicht dauerhaft gespeichert werden.");
    }

    public void RemoveFile(string name)
    {
        if (unlinkat(Descriptor, name, 0) != 0)
            throw Failure("Die Datei konnte nicht entfernt werden.");
    }

    public void RemoveWorkspace(string name, RawArchiveDirectory workspace)
    {
        var entry = Find(name);
        if (entry?.FileId != workspace.Identity.FileId || entry.Mount != workspace.Identity.Mount)
            throw new IOException("Das temporäre Verzeichnis wurde ausgetauscht.");
        if (unlinkat(Descriptor, name, 0x200) != 0) // AT_REMOVEDIR
            throw Failure("Das temporäre Verzeichnis konnte nicht entfernt werden.");
    }

    public void Flush()
    {
        if (fsync(Descriptor) != 0)
            throw Failure("Das Verzeichnis konnte nicht dauerhaft gespeichert werden.");
    }

    public void Dispose() => handle.Dispose();

    private static bool IsExclusiveDirectory(RawFileIdentity identity, uint uid) =>
        (identity.Owner == uid || identity.Owner == 0) && (identity.Mode & 0x12) == 0;

    private static bool IsLocalMount(ulong id) => File.ReadLines("/proc/self/mountinfo").Any(line =>
    {
        var separator = line.IndexOf(" - ", StringComparison.Ordinal);
        if (separator < 0 || !line.StartsWith($"{id} ", StringComparison.Ordinal))
            return false;
        return line[(separator + 3)..].Split(' ', 2)[0] is "ext4" or "xfs" or "btrfs";
    });

    private static SafeFileHandle OpenHandle(int directory, string name, int flags) =>
        TakeHandle(openat(directory, name, flags));

    private static SafeFileHandle TakeHandle(int fd) => fd < 0
        ? throw Failure("Die Archivdatei oder das Archivverzeichnis konnte nicht sicher geöffnet werden.")
        : new SafeFileHandle(fd, ownsHandle: true);

    private static RawFileIdentity Inspect(SafeFileHandle fd)
    {
        if (statx(fd.DangerousGetHandle().ToInt32(), "", AtEmptyPath, BasicStats | BirthTime | MountId, out var stat) != 0)
            throw Failure("Die Dateiidentität konnte nicht ermittelt werden.");
        if ((stat.Mask & (BasicStats | MountId)) != (BasicStats | MountId))
            throw new IOException("Das Dateisystem liefert keine vollständige Dateiidentität.");
        return new RawFileIdentity(stat.Mount, stat.DeviceMajor, stat.DeviceMinor, stat.Inode,
            stat.Owner, stat.Mode, stat.Links, stat.Size, stat.ModifiedSeconds, stat.ModifiedNanoseconds,
            stat.ChangedSeconds, stat.ChangedNanoseconds, stat.BirthSeconds, stat.BirthNanoseconds);
    }

    private static IOException Failure(string message) => new(message, new Win32Exception(Marshal.GetLastPInvokeError()));

    // Linux statx has the same layout on amd64 and arm64.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(80)] public long BirthSeconds;
        [FieldOffset(88)] public uint BirthNanoseconds;
        [FieldOffset(96)] public long ChangedSeconds;
        [FieldOffset(104)] public uint ChangedNanoseconds;
        [FieldOffset(112)] public long ModifiedSeconds;
        [FieldOffset(120)] public uint ModifiedNanoseconds;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
        [FieldOffset(144)] public ulong Mount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Timespec(long Seconds, long Nanoseconds);

    [DllImport("libc", SetLastError = true)]
    private static extern int openat(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags,
        uint mask, out Statx stat);

    [DllImport("libc", SetLastError = true)]
    private static extern int mkdirat(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", SetLastError = true)]
    private static extern int renameat2(int source, [MarshalAs(UnmanagedType.LPUTF8Str)] string sourceName,
        int target, [MarshalAs(UnmanagedType.LPUTF8Str)] string targetName, uint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int unlinkat(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int futimens(int fd, Timespec[] times);

    [DllImport("libc")]
    private static extern uint geteuid();

}

internal sealed record RawFileIdentity(ulong Mount, uint DeviceMajor, uint DeviceMinor, ulong Inode,
    uint Owner, uint Mode, uint Links, ulong Size, long ModifiedSeconds, uint ModifiedNanoseconds,
    long ChangedSeconds, uint ChangedNanoseconds, long BirthSeconds, uint BirthNanoseconds)
{
    public bool IsRegular => (Mode & 0xf000) == 0x8000;
    public string FileId =>
        FormattableString.Invariant($"{DeviceMajor}:{DeviceMinor}:{Inode}:{BirthSeconds}:{BirthNanoseconds}");
}

internal sealed record RawFileSnapshot(RawFileIdentity Identity, string Sha256);
