using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public enum DeleteBannerKind { Running, Finished }

/// <summary>
/// The banner above the message list while a delete runs and after it ends (Delete rounds 1): a title, the progress
/// bar while it runs, and a note when other messages are still locked. The user asked for no explanatory text.
/// </summary>
public sealed record DeleteBanner(DeleteBannerKind Kind, string Title, double Fraction, string? Warning)
{
    public const string LockWarning = "Some messages are still locked. They will be available again in about a minute.";

    /// <summary>How long a lock the delete could not release lasts at most; the summary closes after it.</summary>
    public static readonly TimeSpan LockExpiry = TimeSpan.FromMinutes(1);

    public static DeleteBanner Running(DlqDeleteProgress progress)
    {
        string title = progress.WaitingForLocks
            ? $"Waiting up to 1 min for locked messages · {progress.Deleted} of {progress.Total} deleted"
            : $"Deleting {progress.Deleted} of {progress.Total} · round {progress.Round}"
                + (progress.Source is { } source ? $" · {Path(source)} DLQ" : "");
        return new(DeleteBannerKind.Running, title, Share(progress.Deleted, progress.Total), null);
    }

    public static DeleteBanner Finished(DlqDeleteResult result, TimeSpan elapsed, bool stopped)
    {
        int total = result.Outcomes.Count;
        int deleted = result.Outcomes.Count(outcome => outcome.Status == DlqDeleteStatus.Confirmed);
        int uncertain = result.Outcomes.Count(outcome => outcome.Status == DlqDeleteStatus.Uncertain);
        string rounds = result.Rounds == 1 ? "1 round" : $"{result.Rounds} rounds";
        string title = $"{(stopped ? "Stopped: deleted" : "Deleted")} {deleted} of {total} in {rounds} · {Duration(elapsed)}"
            + (uncertain > 0 ? $" · {uncertain} uncertain" : "");
        return new(DeleteBannerKind.Finished, title, Share(deleted, total), result.CleanupIncomplete ? LockWarning : null);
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
