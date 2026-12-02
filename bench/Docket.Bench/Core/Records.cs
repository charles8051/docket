using Docket.Core;

namespace Docket.Bench.Core;

public static class Records
{
    /// <summary>The state of <paramref name="decisionId"/> in a graph built from the files a run left behind.</summary>
    public static RecordState State(DocGraph graph, string decisionId)
    {
        var decision = graph.Decisions.FirstOrDefault(d => d.Id == decisionId);
        if (decision is null)
            return RecordState.Removed;
        if (decision.SupersededBy is null)
            return RecordState.Holds;
        // GraphBuilder adds the superseded-by edge only when the successor resolves.
        if (!graph.Edges.Any(e => e.Kind == "superseded-by" && e.From == decisionId))
            return RecordState.Removed;
        return decision.CitedBy.Count > 0 ? RecordState.StaleCitation : RecordState.Superseded;
    }
}
