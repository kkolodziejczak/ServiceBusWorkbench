using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <summary>
/// Deliveries indexed by the replay family they belong to, under the rules of <see cref="ReplayLineage.BelongsTo"/>, so
/// many families can be matched without hashing every delivery for each of them. A delivery whose lineage is invalid or
/// conflicts with a family belongs only to the family it is the root of.
/// </summary>
public sealed class ReplayFamilyMembers
{
    private readonly HashSet<string> roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Root, Guid FamilyId, EntityAddress Source, string OriginalId)> lineages = [];

    public ReplayFamilyMembers(IEnumerable<MessageDelivery> deliveries)
    {
        ArgumentNullException.ThrowIfNull(deliveries);
        foreach (var delivery in deliveries)
        {
            roots.Add(ReplayLineage.Fingerprint(delivery));
            try
            {
                if (ReplayLineage.ReadLineage(delivery.Message.ApplicationProperties) is { } lineage) lineages.Add(Key(lineage));
            }
            catch (ArgumentException) { }
        }
    }

    public bool Include(ReplayFamilyState family)
    {
        try { ReplayLineage.ValidateFamily(family); }
        catch (ArgumentException) { return false; }
        return roots.Contains(family.RootFingerprint) || lineages.Contains(Key(family));
    }

    private static (string, Guid, EntityAddress, string) Key(ReplayFamilyState family) =>
        (family.RootFingerprint.ToUpperInvariant(), family.FamilyId, family.OriginalSource, family.OriginalMessageId);
}
