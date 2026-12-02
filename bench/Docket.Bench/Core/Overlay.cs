namespace Docket.Bench.Core;

public static class Overlay
{
    /// <summary>
    /// The suffix of an overlay file that would otherwise be read as part of the repository holding the benchmark: a
    /// markdown file under <c>bench/solutions/</c> carries the fixture's doc ids, and docket would report them as
    /// duplicates.
    /// </summary>
    public const string Suffix = ".overlay";

    /// <summary><paramref name="files"/> with each overlay file written over it, <see cref="Suffix"/> removed.</summary>
    public static IReadOnlyDictionary<string, string> Apply(IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, string> overlay)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in overlay)
            result[Target(path)] = text;
        return result;
    }

    public static string Target(string path) => path.EndsWith(Suffix, StringComparison.Ordinal) ? path[..^Suffix.Length] : path;
}
