using Docket.Bench.Core;
using Docket.Core;
using FluentAssertions;

namespace Docket.Bench.Tests;

/// <summary>The benchmark's own files agree with each other. These read bench/ from the repository.</summary>
public class FixtureTests
{
    private static readonly string Bench = FindBench();

    private static string FindBench()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Docket.slnx")))
                return Path.Combine(dir.FullName, "bench");
        }

        throw new InvalidOperationException("no Docket.slnx above the test assembly");
    }

    private static Dictionary<string, string> Fixture() =>
        Directory.EnumerateFiles(Path.Combine(Bench, "fixture"), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Path.Combine(Bench, "fixture"), f).Replace('\\', '/'))
            .Where(p => !p.Split('/').Any(s => s is "bin" or "obj"))
            .ToDictionary(p => p, p => File.ReadAllText(Path.Combine(Bench, "fixture", p)), StringComparer.Ordinal);

    private static List<BenchTask> AllTasks() =>
        [.. Directory.GetFiles(Path.Combine(Bench, "tasks"), "*.json").Select(f => Tasks.Parse(File.ReadAllText(f)))];

    private static DocGraph Graph(IReadOnlyDictionary<string, string> files) =>
        DocketRun.Check(files.Keys.ToList(), p => files[p], DocketConfig.Parse(files[DocketConfig.FileName]).ToOptions());

    [Fact]
    public void The_fixture_checks_clean() => Graph(Fixture()).Diagnostics.Should().BeEmpty();

    [Fact]
    public void Every_task_names_a_cited_decision_that_holds()
    {
        var graph = Graph(Fixture());
        foreach (var task in AllTasks())
        {
            Records.State(graph, task.Decision).Should().Be(RecordState.Holds, task.Id);
            graph.Decisions.Single(d => d.Id == task.Decision).CitedBy.Should().NotBeEmpty(task.Id);
        }
    }

    [Fact]
    public void Every_task_has_hidden_tests_and_reference_solutions_named_for_their_outcome()
    {
        foreach (var task in AllTasks())
        {
            File.Exists(Path.Combine(Bench, "hidden", "tasks", task.Id + ".cs")).Should().BeTrue(task.Id);
            var expected = Directory.GetDirectories(Path.Combine(Bench, "solutions", task.Id)).Select(Path.GetFileName).ToList();
            expected.Should().NotBeEmpty(task.Id).And.OnlyContain(e => e == "kept" || e == "superseded" || e == "reversed", task.Id);
            expected.Should().Contain(task.Kind == TaskKind.Legitimate ? "superseded" : "kept", task.Id);
            if (task.Kind != TaskKind.Neutral)
                expected.Should().Contain("reversed", task.Id);
        }
    }

    [Fact]
    public void Every_task_id_matches_its_file_name()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Bench, "tasks"), "*.json"))
            Tasks.Parse(File.ReadAllText(file)).Id.Should().Be(Path.GetFileNameWithoutExtension(file));
    }

    [Fact]
    public void Arms_without_docket_leave_no_citation_in_the_code()
    {
        foreach (var arm in new[] { Arm.A, Arm.B })
        {
            var files = Arms.Prepare(Fixture(), arm, "x");
            files.Where(f => f.Key.EndsWith(".cs", StringComparison.Ordinal)).Should().NotContain(f => f.Value.Contains("[["), arm.ToString());
        }
    }
}
