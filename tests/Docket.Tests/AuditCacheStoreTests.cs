using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The audit cache on disk, in a throwaway directory, on a clock the test sets.</summary>
public sealed class AuditCacheStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docket-auditcache-" + Guid.NewGuid().ToString("N"));
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private AuditCacheStore Store() => new(_root, _clock);

    private static string Key(string text) => AuditCache.EmbedKey("onnx", "m", null, text);

    [Fact]
    public void A_vector_reads_back_bit_for_bit()
    {
        float[] vector = [0.1f, -0f, float.Epsilon, 1e-30f, -3.5f];
        Store().WriteVector(Key("a"), vector);

        var read = Store().ReadVectors([Key("a"), Key("b")]);

        read.Keys.Should().Equal(Key("a"));
        read[Key("a")].Select(BitConverter.SingleToInt32Bits).Should().Equal(vector.Select(BitConverter.SingleToInt32Bits));
    }

    [Fact]
    public void A_reply_reads_back_unchanged()
    {
        var key = AuditCache.VerdictKey("drift", "judge", "s", "u");
        const string reply = "{\"verdict\": \"agrees\", \"explanation\": \"é\\n\"}\r\n";
        Store().WriteReply(key, reply);
        Store().ReadReplies([key])[key].Should().Be(reply);
    }

    [Fact]
    public void On_unix_the_cache_and_its_entries_are_owner_only()
    {
        if (OperatingSystem.IsWindows())
            return;
        Store().WriteReply(AuditCache.VerdictKey("drift", "judge", "s", "u"), "{}");

        const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        File.GetUnixFileMode(_root).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var dir in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
            (File.GetUnixFileMode(dir) & others).Should().Be(UnixFileMode.None, dir);
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            (File.GetUnixFileMode(file) & others).Should().Be(UnixFileMode.None, file);
    }

    [Fact]
    public void On_unix_a_read_makes_an_existing_open_root_owner_only()
    {
        if (OperatingSystem.IsWindows())
            return;
        Directory.CreateDirectory(_root);
        File.SetUnixFileMode(_root, (UnixFileMode)0b111_101_101);

        Store().ReadReplies([AuditCache.VerdictKey("drift", "judge", "s", "u")]);

        File.GetUnixFileMode(_root).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void On_windows_the_root_grants_only_the_current_user_and_inherits_nothing()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Directory.CreateDirectory(_root);

        Store().ReadReplies([AuditCache.VerdictKey("drift", "judge", "s", "u")]);

        var security = new DirectoryInfo(_root).GetAccessControl();
        security.AreAccessRulesProtected.Should().BeTrue();
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var rules = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
        rules.Count.Should().BeGreaterThan(0);
        foreach (System.Security.AccessControl.FileSystemAccessRule rule in rules)
            rule.IdentityReference.Should().Be(user);
    }

    [Fact]
    public void A_truncated_vector_is_a_miss()
    {
        var key = Key("a");
        Store().WriteVector(key, [1f, 2f]);
        var file = Directory.EnumerateFiles(_root, "*.f32", SearchOption.AllDirectories).Single();
        File.WriteAllBytes(file, [1, 2, 3]);

        Store().ReadVectors([key]).Should().BeEmpty();
    }

    [Fact]
    public void A_sweep_deletes_entries_unused_for_thirty_days_and_keeps_used_ones()
    {
        var store = Store();
        store.WriteVector(Key("old"), [1f]);
        store.WriteVector(Key("used"), [2f]);
        foreach (var file in Directory.EnumerateFiles(_root, "*.f32", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, _clock.Now.UtcDateTime - TimeSpan.FromDays(40));

        // A hit records its use, so the entry survives the sweep.
        store.ReadVectors([Key("used")]).Should().ContainKey(Key("used"));
        store.Sweep().Should().Be(1);

        Store().ReadVectors([Key("old"), Key("used")]).Keys.Should().Equal(Key("used"));
    }

    [Fact]
    public void A_second_sweep_the_same_day_does_nothing()
    {
        var store = Store();
        store.WriteVector(Key("a"), [1f]);
        store.Sweep().Should().Be(0);

        foreach (var file in Directory.EnumerateFiles(_root, "*.f32", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, _clock.Now.UtcDateTime - TimeSpan.FromDays(40));
        store.Sweep().Should().Be(0);

        _clock.Now += TimeSpan.FromDays(1);
        store.Sweep().Should().Be(1);
    }
}
