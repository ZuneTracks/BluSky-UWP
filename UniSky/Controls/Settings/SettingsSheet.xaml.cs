using System;
using UniSky.Helpers;
using Microsoft.Extensions.DependencyInjection;
using UniSky.Controls.Moderation;
using UniSky.Controls.Overlay;
using UniSky.Controls.Sheet;
using UniSky.Services;
using UniSky.ViewModels.Settings;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace UniSky.Controls.Settings;

public sealed partial class SettingsSheet : SheetControl
{
    public SettingsSheet()
    {
        this.InitializeComponent();
        this.Showing += OnShowing;
        this.Hiding += OnHiding;
    }

    private void OnShowing(IOverlayControl sender, OverlayShowingEventArgs args)
    {
        this.DataContext = ActivatorUtilities.CreateInstance<SettingsViewModel>(ServiceContainer.Scoped);
    }

    // XamlRoot only exists from 1903; on 15063 there's only one window, so null is fine.
    private XamlRoot DialogRoot
        => ApiInformation.IsApiContractPresent(typeof(UniversalApiContract).FullName, 8) ? XamlRoot : null;

    private async void MutedWordsButton_Click(object sender, RoutedEventArgs e)
        => await MuteWordsDialog.ShowAsync(xamlRoot: DialogRoot);

    private async void MutedAccountsButton_Click(object sender, RoutedEventArgs e)
        => await AccountListDialog.ShowMutedAsync(DialogRoot);

    private async void BlockedAccountsButton_Click(object sender, RoutedEventArgs e)
        => await AccountListDialog.ShowBlockedAsync(DialogRoot);

    private async void CopyDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await DiagnosticLog.WriteAsync("Diagnostic log copied from Settings.");
            var log = await DiagnosticLog.ReadAsync();
            if (DiagnosticLog.LastWriteError is { } writeError)
                log += Environment.NewLine + "Last log write error: " + writeError;

            if (string.IsNullOrWhiteSpace(log))
            {
                ShowDiagnosticsStatus("The diagnostic log is empty, and no write errors were recorded.");
                return;
            }

            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(log);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            ShowDiagnosticsStatus($"Copied {log.Length:N0} characters to the clipboard.");
        }
        catch (Exception ex)
        {
            ShowDiagnosticsStatus("Couldn't copy the log: " + ex.Message);
        }
    }

    private async void ClearDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await DiagnosticLog.ClearAsync();
            ShowDiagnosticsStatus("Diagnostic log cleared.");
        }
        catch (Exception ex)
        {
            ShowDiagnosticsStatus("Couldn't clear the log: " + ex.Message);
        }
    }

    private void ShowDiagnosticsStatus(string text)
    {
        DiagnosticsStatus.Text = text ?? string.Empty;
        DiagnosticsStatus.Visibility = Visibility.Visible;
    }

    private async void OnHiding(IOverlayControl sender, OverlayHidingEventArgs args)
    {
        if (!ApiInformation.IsMethodPresent(typeof(CoreApplication).FullName, "RequestRestartAsync"))
            return;

        if (this.DataContext is not SettingsViewModel { IsDirty: true })
            return;

        var deferral = args.GetDeferral();
        try
        {
            var needsRelaunchDialog = new SettingsNeedsRelaunchDialog();
            if (Controller != null && ApiInformation.IsApiContractPresent(typeof(UniversalApiContract).FullName, 8))
                needsRelaunchDialog.XamlRoot = Controller.Root.XamlRoot;

            if (await needsRelaunchDialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await CoreApplication.RequestRestartAsync("");
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
