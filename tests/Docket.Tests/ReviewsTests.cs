using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The reviewed file: its format, notes and the hashes that expire a review. Pure.</summary>
public sealed class ReviewsTests
{
    // Paths and names with the characters the format has to escape: spaces, colons, backslashes, control characters,
    // CRLF and surrogates.
    private static readonly Gen<char> Nasty = Gen.OneOf(
        Gen.Char['a', 'e'],
        Gen.OneOf(new[] { ' ', ':', '\\', '/', '\t', '\r', '\n', '\0', '#', '=', 'é', '\uD83D', '\uDE00' }));

    private static readonly Gen<string> Name = Nasty.Array[1, 10].Select(a => new string(a));

    private static readonly Gen<string> HashGen = Gen.Char["0123456789abcdef"].Array[Reviews.HashLength].Select(a => new string(a));

    private const string Rev = "0123456789abcdef0123456789abcdef01234567";

    private static readonly Gen<Reviews.Entry> EntryGen =
        Gen.Select(Name, Gen.Int[1, 4], HashGen, HashGen, Gen.Int[0, 2], Name)
            .Select(t => new Reviews.Entry(new Reviews.Finding(t.Item1, $"adr/D{t.Item2}", t.Item3, t.Item4), t.Item6, Reviews.Verdicts[t.Item5], Rev));

    private static Reviews.Entry Entry(string path) =>
        new(new Reviews.Finding(path, "adr/D1", "000000000001", "000000000002"), "human", "complies", Rev);

    [Fact]
    public void An_entry_line_parses_back_to_the_same_entry() =>
        EntryGen.Sample(e =>
        {
            Reviews.ParseLine(e.Line).Should().Be(e);
            e.Line.Should().NotContainAny("\n", "\r");
        });

    [Fact]
    public void A_rendered_file_parses_back_to_its_entries() =>
        EntryGen.Array[0, 6].Sample(entries =>
        {
            var (parsed, malformed, _) = Reviews.Parse(Reviews.Render(null, entries));
            malformed.Should().BeEmpty();
            parsed.Should().BeEquivalentTo(entries);
        });

    [Fact]
    public void Rendering_twice_with_the_same_entries_changes_nothing() =>
        EntryGen.Array[0, 6].Sample(entries =>
        {
            var notes = entries.Select(e => e.Line).Distinct().ToDictionary(l => l, _ => "why", StringComparer.Ordinal);
            var once = Reviews.Render(null, entries, notes);
            Reviews.Render(once, entries).Should().Be(once);
        });

    [Fact]
    public void The_code_hash_ignores_indentation_blank_lines_and_citation_markers()
    {
        string[] code = ["fn total() {", "    // [[billing/D2]]", "    let sum = 1;", "}"];
        string[] moved = ["", "", "fn total() {", "", "        // [[billing/D2]] [[billing/D1]]", "\tlet sum = 1;", "}"];

        Reviews.CodeHash(moved, 5, 3, 30).Should().Be(Reviews.CodeHash(code, 2, 3, 30));
    }

    [Fact]
    public void The_code_hash_changes_when_a_line_in_the_window_changes()
    {
        string[] code = ["fn total() {", "    // [[billing/D2]]", "    let sum = 1;", "}"];
        string[] edited = ["fn total() {", "    // [[billing/D2]]", "    let sum = 2;", "}"];

        Reviews.CodeHash(edited, 2, 3, 30).Should().NotBe(Reviews.CodeHash(code, 2, 3, 30));
    }

    [Fact]
    public void The_code_hash_ignores_lines_outside_the_window()
    {
        string[] code = ["// [[billing/D2]]", "a", "b", "c"];
        string[] edited = ["// [[billing/D2]]", "a", "b", "changed"];

        Reviews.CodeHash(edited, 1, 0, 2).Should().Be(Reviews.CodeHash(code, 1, 0, 2));
    }

    [Fact]
    public void The_text_hash_ignores_how_whitespace_is_laid_out() =>
        Gen.String.Sample(text =>
        {
            var spread = string.Join("\n\t ", text.Split(' '));
            Reviews.TextHash(spread).Should().Be(Reviews.TextHash(text));
        });

    [Fact]
    public void A_note_stays_with_its_entry_and_goes_with_it()
    {
        var keep = Entry("a.cs");
        var drop = Entry("b.cs");
        var first = Reviews.Render(null, [keep, drop], new Dictionary<string, string>
        {
            [keep.Line] = "the code totals, D1 is right",
            [drop.Line] = "checked by hand",
        });

        var second = Reviews.Render(first, [keep]);

        second.Should().Contain("# the code totals, D1 is right\n" + keep.Line);
        second.Should().NotContain("checked by hand");
    }

    [Fact]
    public void Comments_set_off_at_the_top_of_the_file_stay()
    {
        var entry = Entry("a.cs");
        var previous = "# Findings reviewed before the 1.0 release.\n\n" + entry.Line + "\n";

        Reviews.Render(previous, [entry]).Should().Contain("# Findings reviewed before the 1.0 release.\n\n");
    }

    [Theory]
    [InlineData("site::a.cs::adr/D1 code=000000000001 decision=000000000002 verdict=complies by=x")]
    [InlineData("site::a.cs::adr/D1::adr/D2 code=000000000001 decision=000000000002 verdict=complies rev=0123456 by=x")]
    [InlineData("site::a.cs::adr/D1 code=00000000000 decision=000000000002 verdict=complies rev=0123456 by=x")]
    [InlineData("site::a.cs::adr/D1 code=00000000000G decision=000000000002 verdict=complies rev=0123456 by=x")]
    [InlineData("site::a.cs::adr/D1 code=000000000001 code=000000000001 decision=000000000002 verdict=complies rev=0123456 by=x")]
    [InlineData("other::a.cs::adr/D1 code=000000000001 decision=000000000002 verdict=complies rev=0123456 by=x")]
    [InlineData("site::a\\u00.cs::adr/D1 code=000000000001 decision=000000000002 verdict=complies rev=0123456 by=x")]
    public void A_line_that_is_not_an_entry_is_reported(string line)
    {
        Reviews.ParseLine(line).Should().BeNull();
        Reviews.Parse("# note\n" + line + "\n").Malformed.Should().Equal(2);
    }

    [Fact]
    public void The_config_reads_the_reviewed_file()
    {
        DocketConfig.Parse("""{ "reviewed": ".docket-reviewed.txt" }""").Reviewed.Should().Be(".docket-reviewed.txt");
        DocketConfig.Parse("""{ "reviewed": "./docs/reviewed.txt" }""").Reviewed.Should().Be("./docs/reviewed.txt");
        DocketConfig.Parse("{}").Reviewed.Should().BeNull();
    }

    [Theory]
    [InlineData("../reviewed.txt")]
    [InlineData("docs/../../reviewed.txt")]
    [InlineData("docs\\..\\..\\reviewed.txt")]
    [InlineData("/etc/reviewed.txt")]
    [InlineData("\\server\\share\\reviewed.txt")]
    [InlineData("C:/reviewed.txt")]
    [InlineData("C:reviewed.txt")]
    [InlineData(".")]
    [InlineData("./")]
    public void A_reviewed_file_outside_the_repository_is_refused(string path)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { reviewed = path });
        var parse = () => DocketConfig.Parse(json);
        parse.Should().Throw<FormatException>().WithMessage("*reviewed*");
    }

    [Fact]
    public void The_code_hash_changes_when_bracketed_text_outside_a_comment_changes()
    {
        string[] code = ["// [[billing/D2]]", "let key = \"[[billing/D1]]\";", "let m = a[[0]];"];
        string[] text = ["// [[billing/D2]]", "let key = \"[[billing/D3]]\";", "let m = a[[0]];"];
        string[] index = ["// [[billing/D2]]", "let key = \"[[billing/D1]]\";", "let m = a[[1]];"];

        var hash = Reviews.CodeHash(code, 1, 3, 30);
        Reviews.CodeHash(text, 1, 3, 30).Should().NotBe(hash);
        Reviews.CodeHash(index, 1, 3, 30).Should().NotBe(hash);
    }

    [Fact]
    public void The_code_hash_keeps_bracketed_comment_text_that_is_not_a_ref()
    {
        string[] code = ["// [[billing/D2]] see [[Not A Ref]]", "x();"];
        string[] edited = ["// [[billing/D2]] see [[Other Words]]", "x();"];

        Reviews.CodeHash(edited, 1, 3, 30).Should().NotBe(Reviews.CodeHash(code, 1, 3, 30));
    }
}
