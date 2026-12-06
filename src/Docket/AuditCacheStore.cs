using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Docket.Core;

namespace Docket;

/// <summary>
/// Shell: the audit cache on disk. One file per entry, named by its <see cref="AuditCache"/> key, under
/// <c>embed/</c> for vectors and <c>verdict/</c> for judge replies. A write lands in a file of its own and is then moved
/// into place, so concurrent runs never read a half-written entry. The cache only saves work: an entry that cannot be
/// read is a miss, and one that cannot be written is dropped.
/// </summary>
internal sealed class AuditCacheStore(string root, TimeProvider clock)
{
    private const string SweptMarker = ".swept";

    private const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private bool writeFailed;

    // Null until the root is first touched; then whether it could be made private. A cache that cannot is not used.
    private bool? rootPrivate;

    public string Root { get; } = root;

    /// <summary><c>DOCKET_AUDIT_CACHE</c> when set; otherwise <c>audit-cache</c> in docket's per-user cache directory.</summary>
    public static string DefaultRoot() =>
        Environment.GetEnvironmentVariable("DOCKET_AUDIT_CACHE") is { Length: > 0 } custom ? custom : Path.Combine(ModelCache.UserCache(), "audit-cache");

    /// <summary>The vectors the cache holds for <paramref name="keys"/>.</summary>
    public IReadOnlyDictionary<string, float[]> ReadVectors(IEnumerable<string> keys) =>
        Read(keys, "embed", ".f32", bytes => bytes.Length > 0 && bytes.Length % sizeof(float) == 0 ? MemoryMarshal.Cast<byte, float>(bytes).ToArray() : null);

    public void WriteVector(string key, float[] vector) => Write("embed", ".f32", key, MemoryMarshal.AsBytes(vector.AsSpan()).ToArray());

    /// <summary>The judge replies the cache holds for <paramref name="keys"/>.</summary>
    public IReadOnlyDictionary<string, string> ReadReplies(IEnumerable<string> keys) =>
        Read(keys, "verdict", ".txt", bytes => Encoding.UTF8.GetString(bytes));

    public void WriteReply(string key, string reply) => Write("verdict", ".txt", key, Encoding.UTF8.GetBytes(reply));

    private Dictionary<string, T> Read<T>(IEnumerable<string> keys, string kind, string extension, Func<byte[], T?> decode)
        where T : class
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var found = new Dictionary<string, T>(StringComparer.Ordinal);
        if (!Directory.Exists(Root) || !SecureRoot())
            return found;
        foreach (var key in keys.Distinct(StringComparer.Ordinal))
        {
            var path = PathOf(kind, extension, key);
            try
            {
                if (!File.Exists(path) || decode(File.ReadAllBytes(path)) is not { } value)
                    continue;
                found[key] = value;
                if (AuditCache.Refresh(File.GetLastWriteTimeUtc(path), now))
                    File.SetLastWriteTimeUtc(path, now);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable is a miss; a failed refresh only lets the entry age out sooner.
            }
        }

        return found;
    }

    private void Write(string kind, string extension, string key, byte[] bytes)
    {
        var path = PathOf(kind, extension, key);
        var part = $"{path}.{Guid.NewGuid():N}.part";
        if (!SecureRoot())
            return;
        try
        {
            CreatePrivate(Path.GetDirectoryName(path)!);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(part, options))
                stream.Write(bytes);
            File.Move(part, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(part);
            if (!writeFailed)
                Console.Error.WriteLine($"docket audit: cache: cannot write to {Root}: {ex.Message}");
            writeFailed = true;
        }
    }

    /// <summary>
    /// Creates the cache root if needed and makes it private, once per store, before anything is read or written.
    /// Entries hold source and decision text. On Unix the root becomes owner-only, whatever the umask. On Windows it gets
    /// an ACL that grants only the current user and inherits nothing, so a <c>DOCKET_AUDIT_CACHE</c> in a shared folder
    /// is private too, and the entries under it inherit that ACL. A root that cannot be made private turns the cache off
    /// for the run, with one warning.
    /// </summary>
    private bool SecureRoot()
    {
        if (rootPrivate is { } known)
            return known;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var user = WindowsIdentity.GetCurrent().User!;
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                var root = new DirectoryInfo(Root);
                if (!root.Exists)
                    root.Create(security);
                root.SetAccessControl(security);
            }
            else
            {
                Directory.CreateDirectory(Root, Owner);
                File.SetUnixFileMode(Root, Owner);
            }

            rootPrivate = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException)
        {
            Console.Error.WriteLine($"docket audit: cache: cannot make {Root} private, so it is not used: {ex.Message}");
            rootPrivate = false;
        }

        return rootPrivate.Value;
    }

    /// <summary>Creates <paramref name="dir"/> and the directories between it and the root, owner-only on Unix.</summary>
    private void CreatePrivate(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(dir);
            return;
        }

        var parent = Path.GetDirectoryName(dir)!;
        if (!string.Equals(Path.GetFullPath(parent), Path.GetFullPath(Root), StringComparison.Ordinal))
            Directory.CreateDirectory(parent, Owner);
        Directory.CreateDirectory(dir, Owner);
    }

    /// <summary>
    /// Deletes the entries unused for <see cref="AuditCache.MaxAge"/>, and leftover staging files as old, at most once
    /// per <see cref="AuditCache.Resolution"/>. Returns how many it deleted.
    /// </summary>
    public int Sweep()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var marker = Path.Combine(Root, SweptMarker);
        try
        {
            if (!Directory.Exists(Root) || !AuditCache.SweepDue(File.Exists(marker) ? File.GetLastWriteTimeUtc(marker) : null, now))
                return 0;
            File.WriteAllText(marker, "");
            File.SetLastWriteTimeUtc(marker, now);
            var deleted = 0;
            foreach (var kind in new[] { "embed", "verdict" })
            {
                var dir = Path.Combine(Root, kind);
                if (!Directory.Exists(dir))
                    continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    if (AuditCache.Expired(File.GetLastWriteTimeUtc(file), now) && TryDelete(file))
                        deleted++;
            }

            return deleted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private string PathOf(string kind, string extension, string key) => Path.Combine(Root, kind, key[..2], key + extension);

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
