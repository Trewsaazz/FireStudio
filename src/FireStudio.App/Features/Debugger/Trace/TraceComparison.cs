namespace FireStudio.App.Features.Debugger.Trace;

// Compares the prefix of a re-run trace with the original trace (plan section 7.9) to detect divergence caused by
// time, sequences, or concurrent data changes before the overridden step.
public static class TraceComparison
{
    // Returns the 1-based step number where the two traces first differ before `beforeStepIndex`, or null when identical.
    public static int? FindFirstDivergence(DebugTrace original, DebugTrace rerun, int beforeStepIndex)
    {
        var orig = original.Events;
        var next = rerun.Events;
        var limit = Math.Max(orig.Count, next.Count);
        var step = 0;
        int i = 0, j = 0;

        while (i < orig.Count || j < next.Count)
        {
            while (i < orig.Count && orig[i].Kind is not (TraceKind.Step or TraceKind.Var or TraceKind.Handler))
                i++;
            while (j < next.Count && next[j].Kind is not (TraceKind.Step or TraceKind.Var or TraceKind.Handler))
                j++;

            if (i >= orig.Count && j >= next.Count)
                break;

            var origIsStep = i < orig.Count && orig[i].Kind is TraceKind.Step or TraceKind.Handler;
            var nextIsStep = j < next.Count && next[j].Kind is TraceKind.Step or TraceKind.Handler;
            if (step == beforeStepIndex)
            {
                if (origIsStep)
                {
                    while (j < next.Count && next[j].Kind == TraceKind.Var)
                        j++;
                    if (j >= next.Count)
                        return step + 1;
                    var oa = orig[i];
                    var nb = next[j];
                    if (oa.Kind != nb.Kind || oa.Depth != nb.Depth || oa.Statement != nb.Statement)
                        return step + 1;
                    return null;
                }
            }
            else if (origIsStep || nextIsStep)
            {
                step++;
            }

            if (i >= orig.Count || j >= next.Count)
                return Math.Max(1, step);

            var a = orig[i];
            var b = next[j];
            if (a.Kind != b.Kind || a.Depth != b.Depth || a.Statement != b.Statement || a.Variable != b.Variable
                || a.Text != b.Text || a.Number != b.Number || a.Length != b.Length
                || !(a.Bytes is null && b.Bytes is null) && (a.Bytes is null || b.Bytes is null || !a.Bytes.AsSpan().SequenceEqual(b.Bytes)))
            {
                return Math.Max(1, step);
            }

            i++;
            j++;
            if (i > limit && j > limit)
                break;
        }

        return null;
    }
}
