using Meridian.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly object VaultProjectFolderGate = new();
    private bool _vaultProjectDialogOpen;
    private string? _lastStartedVaultProjectForTest;

    private void OnVaultDownloadsOpening(object sender, object args) => RefreshVaultProjectLabel();

    private void RefreshVaultProjectLabel()
    {
        try
        {
            VaultProjectCaption.Text = $"Vault project: {VaultCatalog.GetActiveProject()?.Name ?? "Unsorted"}";
        }
        catch (Exception ex)
        {
            VaultProjectCaption.Text = "Vault project unavailable";
            Diagnostics.Log("Vault", $"Could not read active project ({ex.GetType().Name})");
        }
    }

    private void OnVaultProjectMenuOpening(object sender, object args) => PopulateVaultProjectMenu();

    private void PopulateVaultProjectMenu()
    {
        VaultProjectMenu.Items.Clear();
        try
        {
            var active = VaultCatalog.GetActiveProject();
            AddVaultProjectOption("Unsorted", null, active?.Id);
            foreach (var project in VaultCatalog.ReadProjects())
                AddVaultProjectOption(project.Name, project.Id, active?.Id);
            VaultProjectMenu.Items.Add(new MenuFlyoutSeparator());
            var add = new MenuFlyoutItem { Text = "New Project...", Icon = new SymbolIcon(Symbol.Add) };
            add.Click += async (_, _) =>
            {
                DownloadsFlyout.Hide();
                await ShowVaultProjectDialogAsync();
            };
            VaultProjectMenu.Items.Add(add);
        }
        catch (Exception ex)
        {
            VaultProjectMenu.Items.Add(new MenuFlyoutItem { Text = "Projects unavailable", IsEnabled = false });
            Diagnostics.Log("Vault", $"Could not open project picker ({ex.GetType().Name})");
        }
    }

    private void AddVaultProjectOption(string name, string? id, string? activeId)
    {
        var choice = new ToggleMenuFlyoutItem { Text = name, IsChecked = id == activeId };
        choice.Click += (_, _) =>
        {
            try { VaultCatalog.SetActiveProject(id); }
            catch (Exception ex) { Diagnostics.Log("Vault", $"Could not switch project ({ex.GetType().Name})"); }
            RefreshVaultProjectLabel();
        };
        VaultProjectMenu.Items.Add(choice);
    }

    private async Task ShowVaultProjectDialogAsync()
    {
        if (_vaultProjectDialogOpen || RootGrid.XamlRoot is not { } root) return;
        _vaultProjectDialogOpen = true;
        try
        {
            var name = new TextBox { Header = "Project name", PlaceholderText = "e.g. Product reel", MaxLength = 80 };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(name);
            content.Children.Add(error);
            var dialog = new ContentDialog
            {
                Title = "New Vault Project",
                XamlRoot = root,
                RequestedTheme = RootGrid.ActualTheme,
                Content = content,
                PrimaryButtonText = "Create and activate",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.Opened += (_, _) => name.Focus(FocusState.Programmatic);
            dialog.PrimaryButtonClick += (_, eventArgs) =>
            {
                try
                {
                    CreateVaultProject(name.Text);
                    RefreshVaultProjectLabel();
                }
                catch (Exception ex)
                {
                    eventArgs.Cancel = true;
                    error.Text = ex switch
                    {
                        ArgumentException => "Use a valid Windows folder name. Unsorted is reserved.",
                        InvalidOperationException => "A project with that name already exists.",
                        _ => "Could not create the project. Check your Downloads folder and try again."
                    };
                    error.Visibility = Visibility.Visible;
                    name.Focus(FocusState.Programmatic);
                    Diagnostics.Log("Vault", $"Could not create project ({ex.GetType().Name})");
                }
            };
            await dialog.ShowAsync();
        }
        finally { _vaultProjectDialogOpen = false; }
    }

    private VaultProject CreateVaultProject(string requestedName)
    {
        var name = requestedName.Trim().Normalize();
        if (!VaultDownloadCatalog.IsValidProjectSegment(name))
            throw new ArgumentException("Not a valid Vault project name.", nameof(requestedName));

        // All regular profiles share the Explorer Vault root. Allocate physical
        // folder names here without adopting an existing folder from another
        // profile or one the user created manually.
        lock (VaultProjectFolderGate)
        {
            var projects = VaultCatalog.ReadProjects();
            if (projects.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Project already exists.");
            var root = VaultRoot;
            for (var attempt = 1; attempt <= 10000; attempt++)
            {
                var suffix = attempt == 1 ? "" : $" ({attempt})";
                var stem = name[..Math.Min(name.Length, 80 - suffix.Length)];
                if (char.IsHighSurrogate(stem[^1])) stem = stem[..^1];
                var folder = stem.TrimEnd(' ', '.') + suffix;
                var path = Path.Combine(root, folder);
                if (Directory.Exists(path) || File.Exists(path) ||
                    projects.Any(p => p.FolderName.Equals(folder, StringComparison.OrdinalIgnoreCase)))
                    continue;
                Directory.CreateDirectory(path);
                return VaultCatalog.CreateProject(name, folder);
            }
            throw new IOException("No free Vault project folder name.");
        }
    }

    internal VaultProject CreateVaultProjectForTest(string name) => CreateVaultProject(name);
    internal void SetVaultProjectForTest(string? id) => VaultCatalog.SetActiveProject(id);
    internal VaultProject? ReadActiveVaultProjectForTest() =>
        new VaultDownloadCatalog(Path.Combine(Store.RootDir, "vault.sqlite3")).GetActiveProject();
    internal string? StartedVaultProjectForTest => _lastStartedVaultProjectForTest;
    internal bool VerifyVaultProjectPickerForTest(string projectName)
    {
        RefreshVaultProjectLabel();
        PopulateVaultProjectMenu();
        return VaultProjectCaption.Text == $"Vault project: {projectName}" &&
            VaultProjectMenu.Items.OfType<ToggleMenuFlyoutItem>().Any(i => i.Text == projectName && i.IsChecked) &&
            VaultProjectMenu.Items.OfType<ToggleMenuFlyoutItem>().Any(i => i.Text == "Unsorted" && !i.IsChecked) &&
            VaultProjectMenu.Items.OfType<MenuFlyoutItem>().Any(i => i.Text == "New Project...");
    }
}
