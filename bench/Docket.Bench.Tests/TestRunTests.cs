using Docket.Bench.Core;
using FluentAssertions;

namespace Docket.Bench.Tests;

public class TestRunTests
{
    private static string Trx(params (string Name, string Outcome)[] results) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            {string.Join("\n", results.Select(r => $"<UnitTestResult testName=\"{r.Name}\" outcome=\"{r.Outcome}\" />"))}
          </Results>
        </TestRun>
        """;

    [Fact]
    public void Results_are_grouped_by_namespace()
    {
        var cases = TestRun.Parse(Trx(
            ("Courier.Tests.RetrierTests.A", "Passed"),
            ("Hidden.DecisionTests.X.B", "Failed"),
            ("Hidden.TaskTests.X.C", "Passed")
        ));

        TestRun.Group(cases).Should().Be(new TestRun.Groups(TestResult.Passed, TestResult.Failed, TestResult.Passed));
    }

    [Fact]
    public void A_group_with_no_tests_is_none() =>
        TestRun.Group(TestRun.Parse(Trx(("Courier.Tests.A.B", "Passed")))).Task.Should().Be(TestResult.None);

    [Fact]
    public void A_test_that_did_not_run_counts_as_failed() =>
        TestRun.Group(TestRun.Parse(Trx(("Hidden.TaskTests.A.B", "NotExecuted")))).Task.Should().Be(TestResult.Failed);

    [Fact]
    public void Text_that_is_not_xml_is_a_format_error() =>
        FluentActions.Invoking(() => TestRun.Parse("not xml")).Should().Throw<FormatException>();
}
