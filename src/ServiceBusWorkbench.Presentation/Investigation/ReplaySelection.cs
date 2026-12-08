using ServiceBusWorkbench.Presentation.Investigation.Inspection;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed record ReplaySelectionState(IReadOnlyList<MessageDelivery> Targets, string? EditedBody, string? Problem)
{
    public bool CanReplay => Targets.Count > 0 && Problem is null;
}

public static class ReplaySelection
{
    public static ReplaySelectionState Evaluate(bool connected, IReadOnlyList<MessageRow> rows,
        MessageRow? focused, DeliveryInspector inspector)
    {
        if (!connected) return new([], null, null);
        // Replay acts on the checked messages only, like Delete; a focused message alone is not a target (DEC-090).
        var targets = rows.Where(row => row.IsSelected).ToArray();
        var deliveries = targets.Select(row => row.Delivery).ToArray();
        if (targets.Any(row => !row.IsDeadLetter))
            return new(deliveries, null, "Select only dead-letter messages to replay.");
        if (focused is not null && inspector.Current?.Identity == focused.Key && inspector.IsDirty)
        {
            if (targets.Length == 0) return new([], null, "Check this message to replay its edited JSON.");
            if (targets.Length != 1 || targets[0].Key != focused.Key)
                return new(deliveries, null, "Select only this message to replay its edited JSON.");
            return inspector.IsValidJson ? new(deliveries, inspector.Document.Text, null)
                : new(deliveries, null, "Complete the JSON before replaying, or discard your changes.");
        }
        if (targets.Any(row => inspector.HasDraft(row.Key)))
            return new(deliveries, null, "A checked message has a draft. Open it to replay or discard its changes.");
        return new(deliveries, null, null);
    }
}
