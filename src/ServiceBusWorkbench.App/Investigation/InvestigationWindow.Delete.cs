using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

public partial class InvestigationWindow
{
    private void UpdateDeleteSurface()
    {
        var delete = actions.Delete;
        if (DeleteButton.Content is StackPanel panel && panel.Children.OfType<TextBlock>().FirstOrDefault() is { } text) text.Text = delete.Label;
        AutomationProperties.SetName(DeleteButton, delete.Label);
        DeleteButton.IsEnabled = delete.IsEnabled;
        DeleteButton.ToolTip = delete.ToolTip;
    }

    private async void Delete_Click(object sender, RoutedEventArgs e) => await actions.DeleteAsync();

    /// <summary>Shows the running delete or the summary of the last one above the list (Delete rounds 1).</summary>
    private void UpdateDeleteBanner()
    {
        var banner = actions.DeleteBanner;
        DeleteBannerPanel.Visibility = banner is null ? Visibility.Collapsed : Visibility.Visible;
        if (banner is null) return;
        bool running = banner.Kind == DeleteBannerKind.Running;
        DeleteBannerTitle.Text = banner.Title;
        DeleteBannerDone.Width = new GridLength(banner.Fraction, GridUnitType.Star);
        DeleteBannerLeft.Width = new GridLength(1 - banner.Fraction, GridUnitType.Star);
        DeleteBannerBar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        DeleteBannerStop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        DeleteBannerStop.IsEnabled = actions.Delete.IsEnabled;
        DeleteBannerClose.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        DeleteBannerWarningText.Text = banner.Warning ?? "";
        DeleteBannerWarning.Visibility = banner.Warning is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Shows the check of the loaded list for removed messages above the list (List check 1).</summary>
    private void UpdateListCheckBanner()
    {
        var check = workspace.Search.IsActive ? null : workspace.Browse.ListCheck;
        ListCheckBanner.Visibility = check is null ? Visibility.Collapsed : Visibility.Visible;
        if (check is null) return;
        ListCheckTitle.Text = check.Title;
        ListCheckDone.Width = new GridLength(check.Fraction, GridUnitType.Star);
        ListCheckLeft.Width = new GridLength(1 - check.Fraction, GridUnitType.Star);
    }

    private void ListCheckStop_Click(object sender, RoutedEventArgs e) => workspace.Browse.StopListCheck();

    private async void DeleteBannerStop_Click(object sender, RoutedEventArgs e)
    {
        if (actions.IsDeletePending) await actions.DeleteAsync();
    }

    private void DeleteBannerClose_Click(object sender, RoutedEventArgs e) => actions.CloseDeleteBanner();

    IReadOnlyList<MessageDelivery>? IMessageActionsHost.ConfirmDelete(IReadOnlyList<MessageDelivery> targets)
    {
        var confirmation = new DeleteMessagesWindow(targets, workspace.SelectedProfile.ColorHex) { Owner = this };
        return confirmation.ShowDialog() == true ? confirmation.Targets : null;
    }

    private void ActionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageActionsViewModel.Delete)) { UpdateDeleteSurface(); if (!closing) UpdateDeleteBanner(); }
        else if (e.PropertyName == nameof(MessageActionsViewModel.DeleteBanner) && !closing) UpdateDeleteBanner();
        else if (e.PropertyName == nameof(MessageActionsViewModel.Replay) && !closing) UpdateReplaySurface();
        else if (e.PropertyName is nameof(MessageActionsViewModel.IsDeletePending) or nameof(MessageActionsViewModel.IsReplayPending)
            && !closing) UpdateInspector();
    }
}
