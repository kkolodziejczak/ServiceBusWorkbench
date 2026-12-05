using CommunityToolkit.Mvvm.Input;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// Reviews prepared dead-letter replays before anything is sent. Each copy's new message ID can be edited, and Replay
/// is available only while every ID is valid and names one copy: not the original's ID, not an ID an earlier replay in
/// this namespace used, and not another row's. The caller sends each candidate with the ID at the same index of
/// <see cref="ReviewedIds"/>.
/// </summary>
public sealed class ReplayReviewViewModel
{
    private readonly IReadOnlySet<string> replayIdsInUse;
    private HashSet<string>? repeatedIds;

    /// <param name="replayIdsInUse">The message IDs of replays already in history for this namespace.</param>
    public ReplayReviewViewModel(string profileName, IReadOnlyList<PreparedReplay> candidates, IReadOnlySet<string>? replayIdsInUse = null)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0 || candidates.Any(candidate => candidate is null))
            throw new ArgumentException("Select messages to replay.", nameof(candidates));
        ProfileName = profileName;
        this.replayIdsInUse = replayIdsInUse ?? new HashSet<string>();
        Heading = candidates.Count == 1 ? "Replay 1 message" : $"Replay {candidates.Count} messages";
        ConfirmCommand = new RelayCommand(Confirm, CanConfirm);
        CancelCommand = new RelayCommand(() => Completed?.Invoke(false));
        Rows = Array.AsReadOnly(candidates.Select(candidate => new ReplayReviewRow(candidate, IdChanged, EditId, IdConflict)).ToArray());
    }

    /// <summary>Raised with <c>true</c> when the user confirms and <c>false</c> when they cancel.</summary>
    public event Action<bool>? Completed;

    /// <summary>Raised when the user asks to edit a row's message ID; the view moves focus to that row's ID field.</summary>
    public event Action<ReplayReviewRow>? IdFocusRequested;

    /// <summary>The dialog heading, which is also the confirm button's label.</summary>
    public string Heading { get; }

    public string ProfileName { get; }

    public IReadOnlyList<ReplayReviewRow> Rows { get; }

    public IReadOnlyList<string> ReviewedIds => Rows.Select(row => row.MessageId).ToArray();

    public RelayCommand ConfirmCommand { get; }

    public RelayCommand CancelCommand { get; }

    // Editing one ID can end or start a clash with another row, so every row checks its ID again.
    private void IdChanged()
    {
        repeatedIds = null;
        foreach (var row in Rows) row.Revalidate();
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private string? IdConflict(ReplayReviewRow row)
    {
        const string Remedy = " Enter a new ID, or reset to the generated one.";
        repeatedIds ??= Rows.GroupBy(other => other.MessageId, StringComparer.Ordinal).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        return row.MessageId == row.OriginalId ? "This is the original message's ID, so the copy could not be told apart." + Remedy
            : replayIdsInUse.Contains(row.MessageId) ? "An earlier replay in Replay history uses this ID." + Remedy
            : repeatedIds.Contains(row.MessageId) ? "Another copy in this replay uses this ID." + Remedy
            : null;
    }

    private void EditId(ReplayReviewRow row) => IdFocusRequested?.Invoke(row);

    private void Confirm()
    {
        if (CanConfirm()) Completed?.Invoke(true);
    }

    private bool CanConfirm() => Rows.All(row => row.Problem is null);
}
