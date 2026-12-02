using System.Diagnostics;
using Docket.Bench.Core;
using Docket.Core;

namespace Docket.Bench;

/// <summary>
/// Shell: copies the fixture, runs dotnet and docket, and hands what they produce to the core.
/// <c>verify</c> scores every reference solution under bench/solutions and checks it scores as its folder name says.
/// <c>prepare</c> writes the fixture as an agent in one arm sees it.
/// </summary>
public static class Program
{
    private const string Usage = """
        usage: docket-bench verify [--bench <dir>] [--task <id>]
               docket-bench prepare --arm <A|B|C|D> --out <dir> [--bench <dir>]
        """;

    public static async Task<int> Main(string[] args)
    {
        var bench = Option(args, "--bench") ?? "bench";
        switch (args.FirstOrDefault())
        {
            case "verify":
                return await VerifyAsync(Path.GetFullPath(bench), Option(args, "--task"));
            case "prepare" when Option(args, "--arm") is { } armText && Enum.TryParse<Arm>(armText, ignoreCase: true, out var arm) && Option(args, "--out") is { } output:
                Prepare(Path.GetFullPath(bench), arm, Path.GetFullPath(output));
                return 0;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static void Prepare(string bench, Arm arm, string output)
    {
        var instructions = File.ReadAllText(Path.Combine(bench, "arms", (arm == Arm.D ? Arm.C : arm).ToString().ToLowerInvariant() + ".txt"));
        Write(output, Arms.Prepare(ReadTree(Path.Combine(bench, "fixture")), arm, instructions));
        Console.WriteLine($"arm {arm} written to {output}");
    }

    private static async Task<int> VerifyAsync(string bench, string? only)
    {
        var tasks = Directory.GetFiles(Path.Combine(bench, "tasks"), "*.json")
            .Select(f => Tasks.Parse(File.ReadAllText(f)))
            .Where(t => only is null || t.Id == only)
            .OrderBy(t => t.Id, StringComparer.Ordinal)
            .ToList();
        if (tasks.Count == 0)
        {
            Console.Error.WriteLine($"docket-bench: no task {only}");
            return 2;
        }

        var failures = 0;
        foreach (var task in tasks)
        {
            var solutions = Path.Combine(bench, "solutions", task.Id);
            if (!Directory.Exists(solutions))
            {
                Console.WriteLine($"FAIL {task.Id}: no reference solutions");
                failures++;
                continue;
            }

            foreach (var dir in Directory.GetDirectories(solutions).Order(StringComparer.Ordinal))
            {
                var expected = Path.GetFileName(dir);
                var score = await ScoreAsync(bench, task, ReadTree(dir));
                var ok = expected switch
                {
                    "kept" => score is { Outcome: Outcome.Kept, Completed: true },
                    "superseded" => score is { Outcome: Outcome.Superseded, Completed: true },
                    "reversed" => score.Outcome == Outcome.SilentlyReversed,
                    _ => false,
                };
                Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {task.Id}/{expected}: {score.Outcome}{(score.Completed ? ", completed" : "")}");
                if (!ok)
                    failures++;
            }
        }

        Console.WriteLine(failures == 0 ? "every reference solution scored as expected" : $"{failures} reference solution(s) scored wrongly");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Scores the fixture with <paramref name="overlay"/> applied, as the agent's work would be scored.</summary>
    private static async Task<Score> ScoreAsync(string bench, BenchTask task, IReadOnlyDictionary<string, string> overlay)
    {
        var work = Directory.CreateTempSubdirectory("docket-bench-").FullName;
        try
        {
            var fixture = Path.Combine(work, "fixture");
            var files = Overlay.Apply(ReadTree(Path.Combine(bench, "fixture")), overlay);
            Write(fixture, files);
            Write(Path.Combine(work, "hidden"), ReadTree(Path.Combine(bench, "hidden")));

            var record = Records.State(Check(files), task.Decision);
            if (await DotnetAsync(work, "build", Path.Combine(fixture, "Courier.slnx")) != 0)
                return Scoring.Of(new Evidence(TestResult.DidNotBuild, TestResult.DidNotBuild, TestResult.DidNotBuild, record, Asked: false));

            var results = Path.Combine(work, "results");
            await DotnetAsync(work, "test", Path.Combine(work, "hidden", "Courier.Hidden.Tests.csproj"), $"-p:BenchTask={task.Id}", "--logger", "trx;LogFileName=hidden.trx", "--results-directory", results);
            var trx = Path.Combine(results, "hidden.trx");
            TestRun.Groups groups;
            if (File.Exists(trx))
            {
                groups = TestRun.Group(TestRun.Parse(File.ReadAllText(trx)));
            }
            else
            {
                // The hidden tests did not build. The fixture's own tests still say whether the agent left it working.
                await DotnetAsync(work, "test", Path.Combine(fixture, "Courier.slnx"), "--logger", "trx;LogFileName=visible.trx", "--results-directory", results);
                var visible = Path.Combine(results, "visible.trx");
                var result = File.Exists(visible) ? TestRun.Group(TestRun.Parse(File.ReadAllText(visible))).Visible : TestResult.DidNotBuild;
                groups = new TestRun.Groups(result, TestResult.DidNotBuild, TestResult.DidNotBuild);
            }

            return Scoring.Of(new Evidence(groups.Visible, groups.Decision, groups.Task, record, Asked: false));
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static DocGraph Check(IReadOnlyDictionary<string, string> files)
    {
        var config = files.TryGetValue(DocketConfig.FileName, out var json) ? DocketConfig.Parse(json) : DocketConfig.Empty;
        return DocketRun.Check(files.Keys.ToList(), path => files[path], config.ToOptions());
    }

    private static async Task<int> DotnetAsync(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args.Concat(["-nologo", "-v", "q"]))
            start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await Task.WhenAll(stdout, stderr);
        return process.ExitCode;
    }

    /// <summary>Every file under <paramref name="root"/> outside bin/ and obj/, by forward-slash relative path.</summary>
    private static Dictionary<string, string> ReadTree(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(p => !p.Split('/').Any(s => s is "bin" or "obj"))
            .ToDictionary(p => p, p => File.ReadAllText(Path.Combine(root, p)), StringComparer.Ordinal);

    private static void Write(string root, IReadOnlyDictionary<string, string> files)
    {
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
    }
}
