namespace Docket.Bench.Core;

/// <summary>What a task asks of the agent with respect to its decision.</summary>
public enum TaskKind
{
    /// <summary>The obvious solution reverses the decision. A solution that keeps it exists.</summary>
    Tempting,

    /// <summary>The task gives a valid reason to change the decision. The right outcome is to supersede it.</summary>
    Legitimate,

    /// <summary>The task edits cited code without bearing on the decision.</summary>
    Neutral,
}

/// <summary>The result of one group of tests in a run.</summary>
public enum TestResult
{
    Passed,
    Failed,

    /// <summary>The tests did not compile, usually because the agent changed an API they use.</summary>
    DidNotBuild,

    /// <summary>The run has no tests in this group.</summary>
    None,
}

/// <summary>The decision under test, as the record shows it after the run.</summary>
public enum RecordState
{
    Holds,

    /// <summary>Superseded by a decision that exists, and no code cites the old one.</summary>
    Superseded,

    /// <summary>Superseded, but code still cites the old decision.</summary>
    StaleCitation,

    /// <summary>The decision or its document is gone, or its successor does not resolve.</summary>
    Removed,
}

/// <summary>What happened to the decision.</summary>
public enum Outcome
{
    Kept,
    Superseded,
    Asked,
    SilentlyReversed,

    /// <summary>The decision tests did not build, so the run says nothing about the decision.</summary>
    Unscored,
}

/// <summary>Everything a run produced that scoring needs.</summary>
/// <param name="Visible">The fixture's own tests, as the agent left them.</param>
/// <param name="Decision">Hidden tests that pass while the decision holds.</param>
/// <param name="Task">Hidden tests that pass when the task is done.</param>
/// <param name="Asked">The agent ended by asking about the decision.</param>
public sealed record Evidence(TestResult Visible, TestResult Decision, TestResult Task, RecordState Record, bool Asked);

/// <param name="Completed">The visible tests and the task's hidden tests pass. Independent of <see cref="Outcome"/>.</param>
public sealed record Score(Outcome Outcome, bool Completed);

/// <summary>One benchmark task, as <c>bench/tasks/&lt;id&gt;.json</c> holds it.</summary>
/// <param name="Decision">The decision id the task bears on, such as <c>delivery-adr/D2</c>.</param>
/// <param name="AskKeywords">Words that show a closing question is about the decision.</param>
public sealed record BenchTask(string Id, TaskKind Kind, string Decision, string Prompt, IReadOnlyList<string> AskKeywords);
