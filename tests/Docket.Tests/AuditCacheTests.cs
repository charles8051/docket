using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The audit cache's keys, hit planning and eviction rules. Pure.</summary>
public sealed class AuditCacheTests
{
    // Strings with the characters an encoding could fold together: lone surrogates, a real pair, NUL and separators.
    private static readonly Gen<string> Text = Gen.OneOf(
        Gen.Char['a', 'c'],
        Gen.OneOf(new[] { ' ', '\0', '\n', ':', 'é', '\uD83D', '\uDE00', '�' })).Array[0, 8].Select(a => new string(a));

    private static readonly Gen<string?> Revision = Gen.Bool.SelectMany(none => Text.Select(t => none ? null : (string?)t));

    private static readonly Gen<(string, string, string?, string)> EmbedInputs = Gen.Select(Text, Text, Revision, Text);

    private static readonly Gen<(string, string, string, string)> VerdictInputs = Gen.Select(Text, Text, Text, Text);

    // Keys from a small alphabet, so lists repeat keys and overlap the cache.
    private static readonly Gen<string[]> Keys = Gen.OneOf(new[] { "k0", "k1", "k2", "k3", "k4", "k5" }).Array[0, 12];

    private static string Compute(string key) => "value of " + key;

    [Fact]
    public void Identical_embedding_inputs_give_the_same_key() =>
        EmbedInputs.Sample(t =>
        {
            var (source, model, revision, text) = t;
            AuditCache.EmbedKey(source, model, revision, text).Should().Be(AuditCache.EmbedKey(source, model, revision, text));
        });

    [Fact]
    public void Any_changed_embedding_input_gives_another_key() =>
        Gen.Select(EmbedInputs, EmbedInputs).Sample(t =>
        {
            var (a, b) = t;
            // Revisions null and "" are the same input: no catalogued revision.
            var same = a.Item1 == b.Item1 && a.Item2 == b.Item2 && (a.Item3 ?? "") == (b.Item3 ?? "") && a.Item4 == b.Item4;
            var ka = AuditCache.EmbedKey(a.Item1, a.Item2, a.Item3, a.Item4);
            var kb = AuditCache.EmbedKey(b.Item1, b.Item2, b.Item3, b.Item4);
            (ka == kb).Should().Be(same);
        });

    [Fact]
    public void Identical_verdict_inputs_give_the_same_key() =>
        VerdictInputs.Sample(t =>
        {
            var (check, judge, system, user) = t;
            AuditCache.VerdictKey(check, judge, system, user).Should().Be(AuditCache.VerdictKey(check, judge, system, user));
        });

    [Fact]
    public void Any_changed_verdict_input_gives_another_key() =>
        Gen.Select(VerdictInputs, VerdictInputs).Sample(t =>
        {
            var (a, b) = t;
            var ka = AuditCache.VerdictKey(a.Item1, a.Item2, a.Item3, a.Item4);
            var kb = AuditCache.VerdictKey(b.Item1, b.Item2, b.Item3, b.Item4);
            (ka == kb).Should().Be(a == b);
        });

    [Fact]
    public void Moving_text_across_a_field_boundary_changes_the_key()
    {
        AuditCache.EmbedKey("onnx", "ab", null, "c").Should().NotBe(AuditCache.EmbedKey("onnx", "a", null, "bc"));
        AuditCache.VerdictKey("cite", "m", "sys", "user").Should().NotBe(AuditCache.VerdictKey("cite", "m", "sysuser", ""));
    }

    [Fact]
    public void Lone_surrogates_are_not_folded_into_the_replacement_character()
    {
        AuditCache.EmbedKey("onnx", "m", null, "\uD83D").Should().NotBe(AuditCache.EmbedKey("onnx", "m", null, "\uDE00"));
        AuditCache.EmbedKey("onnx", "m", null, "\uD83D").Should().NotBe(AuditCache.EmbedKey("onnx", "m", null, "�"));
    }

    [Fact]
    public void A_change_to_the_code_window_or_either_decision_asks_afresh()
    {
        // The shape of a cite prompt: the code window and both decisions' text.
        static string Prompt(string code, string cited, string other) => $"{code}\n\n{cited}\n\n{other}";
        var key = AuditCache.VerdictKey("cite", "judge", "system", Prompt("code", "cited", "other"));

        AuditCache.VerdictKey("cite", "judge", "system", Prompt("code!", "cited", "other")).Should().NotBe(key);
        AuditCache.VerdictKey("cite", "judge", "system", Prompt("code", "cited!", "other")).Should().NotBe(key);
        AuditCache.VerdictKey("cite", "judge", "system", Prompt("code", "cited", "other!")).Should().NotBe(key);
        AuditCache.VerdictKey("cite", "judge2", "system", Prompt("code", "cited", "other")).Should().NotBe(key);
        AuditCache.VerdictKey("drift", "judge", "system", Prompt("code", "cited", "other")).Should().NotBe(key);
    }

    [Fact]
    public void A_vector_with_a_non_finite_value_or_an_odd_length_is_not_used()
    {
        var cached = new Dictionary<string, float[]>
        {
            ["a"] = [1f, 0f, 0f],
            ["b"] = [0f, 1f, 0f],
            ["nan"] = [float.NaN, 0f, 0f],
            ["inf"] = [0f, float.PositiveInfinity, 0f],
            ["short"] = [1f],
            ["empty"] = [],
        };
        AuditCache.Usable(cached).Keys.Should().BeEquivalentTo("a", "b");
    }

    [Fact]
    public void An_empty_stored_vector_does_not_decode() =>
        AuditCache.DecodeVector(AuditCache.EncodeVector([])).Should().BeNull();

    [Fact]
    public void A_stored_vector_decodes_bit_for_bit() =>
        Gen.Float.Array[1, 8].Sample(v =>
            AuditCache.DecodeVector(AuditCache.EncodeVector(v))!.Select(BitConverter.SingleToInt32Bits)
                .Should().Equal(v.Select(BitConverter.SingleToInt32Bits)));

    [Fact]
    public void A_truncated_stored_vector_does_not_decode() =>
        Gen.Float.Array[1, 8].SelectMany(v => Gen.Int[1, AuditCache.EncodeVector(v).Length].Select(cut => (v, cut))).Sample(t =>
        {
            var bytes = AuditCache.EncodeVector(t.v);
            AuditCache.DecodeVector(bytes.AsSpan(0, bytes.Length - t.cut)).Should().BeNull();
        });

    [Fact]
    public void A_stored_vector_with_any_byte_changed_does_not_decode() =>
        Gen.Float.Array[0, 8].SelectMany(v => Gen.Int[0, AuditCache.EncodeVector(v).Length - 1].SelectMany(i => Gen.Byte[1, 255].Select(x => (v, i, x)))).Sample(t =>
        {
            var bytes = AuditCache.EncodeVector(t.v);
            bytes[t.i] ^= t.x;
            AuditCache.DecodeVector(bytes).Should().BeNull();
        });

    [Fact]
    public void Given_the_embedder_s_length_a_cached_vector_of_another_is_not_used()
    {
        // The one cached vector is truncated; without the embedder's length it would be the modal one.
        var cached = new Dictionary<string, float[]> { ["truncated"] = [1f, 0f] };
        AuditCache.Usable(cached).Should().ContainKey("truncated");
        AuditCache.Usable(cached, 3).Should().BeEmpty();
    }

    [Fact]
    public void Usable_vectors_have_the_given_length() =>
        Gen.Select(Gen.Float.Array[0, 3].Array[0, 6], Gen.Int[1, 3]).Sample(t =>
        {
            var (vectors, length) = t;
            var cached = vectors.Select((v, i) => ($"k{i}", v)).ToDictionary(e => e.Item1, e => e.v);
            AuditCache.Usable(cached, length).Values.Should().OnlyContain(v => v.Length == length && v.All(float.IsFinite));
        });

    [Fact]
    public void Usable_vectors_are_finite_and_of_one_length() =>
        Gen.Float.Array[0, 3].Array[0, 6].Sample(vectors =>
        {
            var cached = vectors.Select((v, i) => ($"k{i}", v)).ToDictionary(e => e.Item1, e => e.v);
            var usable = AuditCache.Usable(cached);
            usable.Values.Should().OnlyContain(v => v.Length > 0 && v.All(float.IsFinite));
            usable.Values.Select(v => v.Length).Distinct().Should().HaveCountLessThanOrEqualTo(1);
            usable.Should().BeSubsetOf(cached);
        });

    [Fact]
    public void A_bumped_embedding_version_would_change_every_key() =>
        // The version is the first field, so the key depends on it; guard against it being dropped from the key.
        AuditCache.EmbedKey("onnx", "m", "r", "t").Should().NotBe(AuditCache.EmbedKey("1", "onnx", "m", "r"));

    [Theory]
    [InlineData("{\"verdict\": \"agrees\", \"confidence\": 0.9, \"explanation\": \"x\"}", true)]
    [InlineData("```json\n{\"verdict\": \"Drifted\", \"confidence\": 1}\n```", true)]
    [InlineData("{\"error\": \"invalid request\"}", false)]
    [InlineData("{\"verdict\": \"maybe\", \"confidence\": 0.5}", false)]
    [InlineData("{\"verdict\": \"agrees\"}", false)]
    [InlineData("not json", false)]
    public void Only_a_drift_reply_in_the_asked_shape_is_kept(string reply, bool kept) =>
        Audit.IsVerdictReply(reply).Should().Be(kept);

    [Theory]
    [InlineData("{\"follows\": \"other\", \"confidence\": 0.7}", true)]
    [InlineData("{\"follows\": \"neither\", \"confidence\": 0}", true)]
    [InlineData("{\"verdict\": \"agrees\", \"confidence\": 0.9}", false)]
    [InlineData("{\"follows\": \"unsure\", \"confidence\": 0.2}", false)]
    public void Only_a_cite_reply_in_the_asked_shape_is_kept(string reply, bool kept) =>
        Audit.IsCitationReply(reply).Should().Be(kept);

    [Fact]
    public void Embedding_and_verdict_keys_never_collide() =>
        AuditCache.EmbedKey("a", "b", "c", "d").Should().NotBe(AuditCache.VerdictKey("a", "b", "c", "d"));

    [Fact]
    public void Misses_are_the_uncached_keys_each_once_in_order_first_seen()
    {
        var cached = new Dictionary<string, string> { ["b"] = "B" };
        AuditCache.Misses(["c", "b", "a", "c", "b"], cached).Should().Equal("c", "a");
    }

    [Fact]
    public void A_warm_cache_assembles_what_a_cold_one_computes() =>
        Gen.Select(Keys, Keys).Sample(t =>
        {
            var (keys, warmed) = t;
            var empty = new Dictionary<string, string>();
            var cold = AuditCache.Assemble(keys, empty, AuditCache.Misses(keys, empty).ToDictionary(k => k, Compute));

            // A cache filled by an earlier run over other keys, some shared.
            var cache = warmed.Distinct().ToDictionary(k => k, Compute);
            var misses = AuditCache.Misses(keys, cache);
            misses.Should().OnlyHaveUniqueItems();
            misses.Intersect(cache.Keys).Should().BeEmpty();
            keys.Where(k => !cache.ContainsKey(k)).Except(misses).Should().BeEmpty();
            var warm = AuditCache.Assemble(keys, cache, misses.ToDictionary(k => k, Compute));

            warm.Should().Equal(cold).And.Equal(keys.Select(Compute));
        });

    [Fact]
    public void A_fully_warm_cache_computes_nothing() =>
        Keys.Sample(keys =>
        {
            var cache = keys.Distinct().ToDictionary(k => k, Compute);
            AuditCache.Misses(keys, cache).Should().BeEmpty();
        });

    [Fact]
    public void Planned_asks_split_the_items_and_stay_within_the_budget() =>
        Gen.Select(Keys, Keys, Gen.Int[0, 15]).Sample(t =>
        {
            var (keys, warmed, budget) = t;
            var cached = warmed.ToHashSet();
            var plan = AuditCache.PlanAsks(keys, cached.Contains, budget);

            plan.Cached.Concat(plan.Ask).Concat(plan.Skipped).Order().Should().Equal(Enumerable.Range(0, keys.Length));
            plan.Cached.Should().OnlyContain(i => cached.Contains(keys[i]));
            plan.Ask.Concat(plan.Skipped).Should().OnlyContain(i => !cached.Contains(keys[i]));
            plan.Ask.Count.Should().Be(Math.Min(budget, keys.Count(k => !cached.Contains(k))));
            plan.Skipped.Should().OnlyContain(s => plan.Ask.All(a => a < s));
            plan.Answered.Should().BeInAscendingOrder();
        });

    [Fact]
    public void Without_a_cap_a_warm_run_answers_as_a_cold_run_does() =>
        Gen.Select(Keys, Keys).Sample(t =>
        {
            var (keys, warmed) = t;
            // A deterministic judge: the same prompt gets the same reply, as the cache assumes.
            var cachedReplies = warmed.Distinct().ToDictionary(k => k, Compute);

            static IReadOnlyList<string> Run(string[] keys, IReadOnlyDictionary<string, string> cache)
            {
                var plan = AuditCache.PlanAsks(keys, cache.ContainsKey, int.MaxValue);
                return [.. plan.Answered.Select(i => cache.TryGetValue(keys[i], out var r) ? r : Compute(keys[i]))];
            }

            Run(keys, cachedReplies).Should().Equal(Run(keys, new Dictionary<string, string>()));
        });

    [Fact]
    public void Under_a_cap_a_warm_run_answers_at_least_what_a_cold_run_does() =>
        Gen.Select(Keys, Keys, Gen.Int[0, 15]).Sample(t =>
        {
            var (keys, warmed, budget) = t;
            var cold = AuditCache.PlanAsks(keys, _ => false, budget);
            var warm = AuditCache.PlanAsks(keys, warmed.ToHashSet().Contains, budget);
            cold.Answered.Except(warm.Answered).Should().BeEmpty();
        });

    [Fact]
    public void An_entry_expires_after_thirty_days_unused()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        AuditCache.Expired(now - TimeSpan.FromDays(30), now).Should().BeFalse();
        AuditCache.Expired(now - TimeSpan.FromDays(31), now).Should().BeTrue();
    }

    [Fact]
    public void A_sweep_runs_at_most_once_a_day()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        AuditCache.SweepDue(null, now).Should().BeTrue();
        AuditCache.SweepDue(now - TimeSpan.FromHours(23), now).Should().BeFalse();
        AuditCache.SweepDue(now - TimeSpan.FromDays(1), now).Should().BeTrue();
        // A marker from the future, as after a clock change, does not hold sweeps off.
        AuditCache.SweepDue(now + TimeSpan.FromDays(3), now).Should().BeTrue();
    }

    [Fact]
    public void A_hit_records_its_use_once_a_day()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        AuditCache.Refresh(now - TimeSpan.FromHours(2), now).Should().BeFalse();
        AuditCache.Refresh(now - TimeSpan.FromDays(2), now).Should().BeTrue();
        AuditCache.Refresh(now + TimeSpan.FromDays(2), now).Should().BeTrue();
    }
}
