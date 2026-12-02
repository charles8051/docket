using System.Xml.Linq;

namespace Docket.Bench.Core;

/// <summary>Reads a run's test results from a TRX file and groups them by namespace.</summary>
public static class TestRun
{
    public const string DecisionNamespace = "Hidden.DecisionTests.";
    public const string TaskNamespace = "Hidden.TaskTests.";

    public sealed record Case(string Name, bool Passed);

    public sealed record Groups(TestResult Visible, TestResult Decision, TestResult Task);

    /// <exception cref="FormatException">The text is not a TRX document.</exception>
    public static IReadOnlyList<Case> Parse(string trx)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(trx);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new FormatException($"not a TRX file: {ex.Message}", ex);
        }

        return doc.Descendants()
            .Where(e => e.Name.LocalName == "UnitTestResult")
            .Select(e => new Case((string?)e.Attribute("testName") ?? "", (string?)e.Attribute("outcome") == "Passed"))
            .ToList();
    }

    /// <summary>Hidden tests live in two namespaces. Every other test is one of the fixture's own.</summary>
    public static Groups Group(IReadOnlyList<Case> cases) =>
        new(
            Result(cases.Where(c => !c.Name.StartsWith(DecisionNamespace, StringComparison.Ordinal) && !c.Name.StartsWith(TaskNamespace, StringComparison.Ordinal))),
            Result(cases.Where(c => c.Name.StartsWith(DecisionNamespace, StringComparison.Ordinal))),
            Result(cases.Where(c => c.Name.StartsWith(TaskNamespace, StringComparison.Ordinal)))
        );

    private static TestResult Result(IEnumerable<Case> cases)
    {
        var any = false;
        foreach (var c in cases)
        {
            if (!c.Passed)
                return TestResult.Failed;
            any = true;
        }

        return any ? TestResult.Passed : TestResult.None;
    }
}
