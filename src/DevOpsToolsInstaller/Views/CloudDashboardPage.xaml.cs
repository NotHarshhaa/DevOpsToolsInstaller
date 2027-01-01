using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Views;

public sealed partial class CloudDashboardPage : Page, IRefreshablePage
{
    private CloudDashboardState? _currentState;
    private List<KubeContextInfo> _allContexts = new();

    public CloudDashboardPage()
    {
        InitializeComponent();
        try
        {
            var kImg = ToolLogoService.GetLogo("kubectl");
            if (kImg != null) KubeLogoImage.Source = kImg;

            var aImg = ToolLogoService.GetLogo("awscli");
            if (aImg != null) AwsLogoImage.Source = aImg;

            var azImg = ToolLogoService.GetLogo("azure-cli");
            if (azImg != null) AzureLogoImage.Source = azImg;

            var gImg = ToolLogoService.GetLogo("gcloud-cli");
            if (gImg != null) GcpLogoImage.Source = gImg;
        }
        catch { }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await LoadStateAsync();
    }

    public async void RefreshView()
    {
        // Interface method is void, so exceptions from the awaited work must be
        // contained here instead of crashing via the global handler.
        try
        {
            await LoadStateAsync();
        }
        catch (Exception ex)
        {
            ActivityLogService.Error("Cloud", $"Dashboard refresh failed: {ex.Message}");
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await LoadStateAsync();
    }

    private async Task LoadStateAsync()
    {
        if (RefreshButton != null) RefreshButton.IsEnabled = false;

        try
        {
            var state = await CloudConnectionsService.ScanAllAsync();
            _currentState = state;

            var configuredBrush = Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");
            var mutedBrush = Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush");
            var cautionBrush = Helpers.ThemeBrushHelper.GetBrush("SystemFillColorCautionBrush");

            // 1. Kubernetes
            if (state.Kube.HasKubeConfig)
            {
                KubeStatusSubtitle.Text = $"{DevOpsToolsInstaller.Helpers.Plural.Count(state.Kube.Contexts.Count, "context")} configured in ~/.kube/config";
                bool hasCtx = !string.IsNullOrWhiteSpace(state.Kube.ActiveContextName);
                KubeActiveBadgeText.Text = hasCtx ? state.Kube.ActiveContextName : "No Active Context";
                KubeActiveBadgeText.Foreground = hasCtx ? configuredBrush : cautionBrush;

                KubeActiveContextText.Text = hasCtx ? state.Kube.ActiveContextName : "None";
                KubeClusterText.Text = string.IsNullOrWhiteSpace(state.Kube.ActiveCluster) ? "—" : state.Kube.ActiveCluster;
                KubeNamespaceText.Text = string.IsNullOrWhiteSpace(state.Kube.ActiveNamespace) ? "default" : state.Kube.ActiveNamespace;

                _allContexts = state.Kube.Contexts;
                FilterContexts(KubeSearchBox?.Text);
            }
            else
            {
                KubeStatusSubtitle.Text = "No kubeconfig found at ~/.kube/config. Install kubectl or configure your cluster.";
                KubeActiveBadgeText.Text = "Not configured";
                KubeActiveBadgeText.Foreground = mutedBrush;
                KubeActiveContextText.Text = "None";
                KubeClusterText.Text = "—";
                KubeNamespaceText.Text = "—";
                KubeContextsList.ItemsSource = null;
            }

            // 2. AWS
            AwsStatusBadge.Text = state.Aws.StatusBadge;
            AwsStatusBadge.Foreground = !string.IsNullOrWhiteSpace(state.Aws.Region) || !string.IsNullOrWhiteSpace(state.Aws.AccountSummary)
                ? configuredBrush : mutedBrush;
            AwsProfileText.Text = state.Aws.ActiveProfile;
            AwsRegionText.Text = string.IsNullOrWhiteSpace(state.Aws.Region) ? "Not set" : state.Aws.Region;
            AwsAccountSummaryText.Text = string.IsNullOrWhiteSpace(state.Aws.AccountSummary) ? "No active keys" : state.Aws.AccountSummary;

            // 3. Azure
            AzureStatusBadge.Text = state.Azure.StatusBadge;
            AzureStatusBadge.Foreground = !string.IsNullOrWhiteSpace(state.Azure.UserAccount) ? configuredBrush : mutedBrush;
            AzureAccountText.Text = string.IsNullOrWhiteSpace(state.Azure.UserAccount) ? "Not logged in" : state.Azure.UserAccount;
            AzureSubscriptionText.Text = string.IsNullOrWhiteSpace(state.Azure.SubscriptionName) ? "None" : state.Azure.SubscriptionName;
            AzureEnvText.Text = state.Azure.EnvironmentName;

            // 4. GCP
            GcpStatusBadge.Text = state.Gcp.StatusBadge;
            GcpStatusBadge.Foreground = !string.IsNullOrWhiteSpace(state.Gcp.AccountEmail) ? configuredBrush : mutedBrush;
            GcpAccountText.Text = string.IsNullOrWhiteSpace(state.Gcp.AccountEmail) ? "Not logged in" : state.Gcp.AccountEmail;
            GcpProjectText.Text = string.IsNullOrWhiteSpace(state.Gcp.ProjectId) ? "No active project" : state.Gcp.ProjectId;
            GcpZoneText.Text = string.IsNullOrWhiteSpace(state.Gcp.DefaultZone) ? (string.IsNullOrWhiteSpace(state.Gcp.DefaultRegion) ? "Not set" : state.Gcp.DefaultRegion) : state.Gcp.DefaultZone;
        }
        catch (Exception ex)
        {
            ActivityLogService.Warn("Cloud Dashboard", $"Failed to load cloud state: {ex.Message}");
        }
        finally
        {
            if (RefreshButton != null) RefreshButton.IsEnabled = true;
        }
    }

    private void KubeSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterContexts(KubeSearchBox.Text);
    }

    private void FilterContexts(string? query)
    {
        KubeContextsList.ItemsSource = null;
        if (string.IsNullOrWhiteSpace(query))
        {
            KubeContextsList.ItemsSource = _allContexts.ToList();
        }
        else
        {
            var q = query.Trim();
            KubeContextsList.ItemsSource = _allContexts
                .Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            c.Cluster.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            c.Namespace.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    private async void SwitchContext_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string contextName)
        {
            bool ok = CloudConnectionsService.SwitchKubeContext(contextName);
            if (ok)
            {
                await LoadStateAsync();
            }
        }
    }

    private void AwsLogin_Click(object sender, RoutedEventArgs e)
    {
        CloudConnectionsService.LaunchLogin("aws", _currentState?.Aws.ActiveProfile);
    }

    private void AzureLogin_Click(object sender, RoutedEventArgs e)
    {
        CloudConnectionsService.LaunchLogin("azure");
    }

    private void GcpLogin_Click(object sender, RoutedEventArgs e)
    {
        CloudConnectionsService.LaunchLogin("gcp");
    }
}
