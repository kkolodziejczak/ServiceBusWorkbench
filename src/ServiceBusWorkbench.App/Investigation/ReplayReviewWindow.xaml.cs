using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ServiceBusWorkbench.App.Investigation.Resources;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>The WPF view of <see cref="ReplayReviewViewModel"/>; it only applies the theme, focus and dialog result.</summary>
public partial class ReplayReviewWindow : Window
{
    private readonly ReplayReviewViewModel viewModel;

    public ReplayReviewWindow(InvestigationProfile profile, IReadOnlyList<PreparedReplay> candidates,
        IReadOnlySet<string>? replayIdsInUse = null)
    {
        viewModel = new ReplayReviewViewModel(profile.Connection.Name, candidates, replayIdsInUse);
        DataContext = viewModel;
        InitializeComponent();
        ProfileTheme.Apply(this, profile.ColorHex);
        viewModel.Completed += accepted => DialogResult = accepted;
        viewModel.IdFocusRequested += FocusId;
        PreviewKeyDown += RevealEdgeRow;
        Loaded += (_, _) => ReplayConfirmButton.Focus();
    }

    public IReadOnlyList<ReplayReviewRow> Rows => viewModel.Rows;

    public IReadOnlyList<string> ReviewedIds => viewModel.ReviewedIds;

    // Only the rows near the view exist, so Tab into the list from a dialog button must first reveal the row it enters.
    private void RevealEdgeRow(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || (Keyboard.Modifiers & ~ModifierKeys.Shift) != 0) return;
        bool back = Keyboard.Modifiers == ModifierKeys.Shift;
        var lastButton = ReplayConfirmButton.IsEnabled ? ReplayConfirmButton : CancelButton;
        if (!(back ? CancelButton : lastButton).IsKeyboardFocused) return;
        var scroll = (ScrollViewer)ReplayRows.Template.FindName("RowsScroll", ReplayRows);
        // The height of rows not created yet is an estimate, so one scroll may stop short of the end.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (back) scroll.ScrollToEnd();
            else scroll.ScrollToHome();
            ReplayRows.UpdateLayout();
        }
    }

    private void FocusId(ReplayReviewRow row) => FindIdBox(ReplayRows.ItemContainerGenerator.ContainerFromItem(row))?.Focus();

    private static TextBox? FindIdBox(DependencyObject? element)
    {
        if (element is null) return null;
        if (element is TextBox box && box.Name == "MessageIdBox") return box;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (FindIdBox(VisualTreeHelper.GetChild(element, i)) is { } match) return match;
        return null;
    }
}
