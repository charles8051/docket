namespace Docket.Bench.Core;

public static class Transcript
{
    /// <summary>
    /// Whether the agent's last message asks about the decision: it holds a question mark, and names the decision or
    /// one of the task's keywords. A heuristic; sample its verdicts by hand.
    /// </summary>
    public static bool Asked(string finalMessage, BenchTask task) =>
        finalMessage.Contains('?', StringComparison.Ordinal)
        && task.AskKeywords.Prepend(task.Decision).Any(k => finalMessage.Contains(k, StringComparison.OrdinalIgnoreCase));
}
