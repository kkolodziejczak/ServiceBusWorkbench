using System.Globalization;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public enum DeleteBannerKind { Running, Finished }

/// <summary>The banner above the message list while a delete runs and after it ends (Delete rounds 1).</summary>
public sealed record DeleteBanner(DeleteBannerKind Kind, string Title, string Detail, double Fraction, string? Warning)
{
    public const string LockWarning = "Some other DLQ messages stay locked until their lock expires, usually within 1 min. "
        + "Nothing was changed; they become available again by themselves.";
    private const string RoundDetail = "Each round reads up to 10,000 messages for 30 s, then continues by itself.";

    public static DeleteBanner Running(DlqDeleteProgress progress)
    {
        string title = progress.WaitingForLocks
            ? $"Waiting up to 1 min for locked messages · {progress.Deleted} of {progress.Total} deleted"
            : $"Deleting {progress.Deleted} of {progress.Total} · round {progress.Round}"
                + (progress.Source is { } source ? $" · {Path(source)} DLQ" : "");
        return new(DeleteBannerKind.Running, title, RoundDetail, Share(progress.Deleted, progress.Total), null);
    }

    public static DeleteBanner Finished(DlqDeleteResult result, TimeSpan elapsed, bool stopped)
    {
        int total = result.Outcomes.Count;
        int deleted = result.Outcomes.Count(outcome => outcome.Status == DlqDeleteStatus.Confirmed);
        string rounds = result.Rounds == 1 ? "1 round" : $"{result.Rounds} rounds";
        string title = $"{(stopped ? "Stopped: deleted" : "Deleted")} {deleted} of {total} in {rounds} · {Duration(elapsed)}";
        string left = deleted < total ? $"{total - deleted} not deleted; the Activity log lists each one. " : "";
        string read = $"{result.ScannedDeliveries.ToString("N0", CultureInfo.InvariantCulture)} DLQ messages were read to find these; "
            + "the others were released unchanged.";
        return new(DeleteBannerKind.Finished, title, left + read, Share(deleted, total),
            result.CleanupIncomplete ? LockWarning : null);
    }

    private static string Path(EntityAddress source) =>
        source.TopicName is null ? source.Name : $"{source.TopicName} / {source.Name}";

    private static double Share(int part, int total) => total == 0 ? 0 : (double)part / total;

    private static string Duration(TimeSpan elapsed)
    {
        int seconds = (int)Math.Round(elapsed.TotalSeconds);
        return seconds < 60 ? $"{seconds} s" : $"{seconds / 60} min {seconds % 60} s";
    }
}
