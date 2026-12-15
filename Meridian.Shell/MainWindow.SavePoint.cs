using System.Text.Json;
using Meridian.Core.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private static readonly JsonSerializerOptions SavePointJson = new(JsonSerializerDefaults.Web);
    private bool _savePointOpen;

    private async void OnSavePointClick(object sender, RoutedEventArgs e) => await ManageSavePointAsync(save: true);
    private async void OnChooseSavePointFieldsClick(object sender, RoutedEventArgs e) =>
        await ManageSavePointAsync(save: true, chooseFields: true);
    private async void OnRestorePointClick(object sender, RoutedEventArgs e) => await ManageSavePointAsync(save: false);

    internal bool VerifySavePointEntryForTest() =>
        ShareFlyout.Items.Contains(SaveDraftMenuItem) && ShareFlyout.Items.Contains(RestoreDraftMenuItem);

    private async Task ManageSavePointAsync(bool save, bool chooseFields = false)
    {
        if (_savePointOpen || RootGrid.XamlRoot is not { } root) return;
        _savePointOpen = true;
        try
        {
            ShareFlyout.Hide();
            if (ActiveTab is not { } tab || tab.Engine.State.Uri is not { } page ||
                !SavePoint.Supports(page) || tab.Engine.State.IsLoading)
            {
                await SavePointNoticeAsync(root, "Save Point", "Open a loaded HTTPS page in this window to use Save Point.");
                return;
            }
            var store = new SavePointStore(Store.RootDir);
            var saved = await store.ReadAsync(page);
            if (!IsCurrentSavePointPage(tab, page)) return;
            var fields = save ? await CaptureSavePointAsync(tab.Engine, page) : saved?.Fields ?? [];
            if (!IsCurrentSavePointPage(tab, page)) return;
            if (save && !chooseFields && saved is not null)
            {
                var (updated, changed) = MergeQuickSave(saved.Fields, fields);
                if (changed)
                {
                    await store.WriteAsync(page, updated);
                    ShowSavePointBanner("Draft saved", "Updated your chosen fields on this PC.");
                }
                else ShowSavePointBanner("Draft unchanged", "No new text was found in your chosen fields.");
                return;
            }
            if (fields.Length == 0)
            {
                await SavePointNoticeAsync(root, "Save Point", save
                    ? "No supported draft text was found. Try a field labeled Description, Comments, or similar."
                    : "There is no saved draft for this exact page.");
                return;
            }

            var instructions = save
                ? "Check only the text you want saved on this PC. Do not save sensitive information."
                : "Choose the text to restore. Meridian fills only matching empty fields and does not submit the form.";
            var dialog = NewSavePointDialog(root, save ? "Save a draft" : "Restore saved draft");
            dialog.PrimaryButtonText = save ? "Save selected" : "Restore selected";
            dialog.IsPrimaryButtonEnabled = false;
            if (!save) dialog.SecondaryButtonText = "Forget draft…";

            var content = new StackPanel { Spacing = 10 };
            content.Children.Add(new TextBlock { Text = page.IdnHost, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            content.Children.Add(new TextBlock { Text = instructions, TextWrapping = TextWrapping.Wrap });
            if (saved is not null)
                content.Children.Add(new TextBlock { Text = save ? "Saving replaces the previous draft for this page."
                    : $"Saved {saved.SavedAt.ToLocalTime():g}", TextWrapping = TextWrapping.Wrap });
            var choices = new List<(CheckBox Box, SavePointField Field)>();
            foreach (var field in fields)
            {
                var row = new StackPanel { Spacing = 2 };
                var box = new CheckBox { Content = field.Label };
                choices.Add((box, field));
                box.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = choices.Any(choice => choice.Box.IsChecked == true);
                box.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = choices.Any(choice => choice.Box.IsChecked == true);
                row.Children.Add(box);
                var preview = new TextBox { Text = field.Value, IsReadOnly = true, AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap, MaxHeight = 115, HorizontalAlignment = HorizontalAlignment.Stretch };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Preview for " + field.Label);
                row.Children.Add(preview);
                content.Children.Add(row);
            }
            dialog.Content = new ScrollViewer { Content = content, MaxHeight = 420 };
            var result = await dialog.ShowAsync();
            if (!IsCurrentSavePointPage(tab, page)) return;
            if (result == ContentDialogResult.Secondary && !save)
            {
                var forget = NewSavePointDialog(root, "Forget this draft?");
                forget.Content = new TextBlock { Text = $"Remove Meridian’s saved draft for this page on {page.IdnHost}?",
                    TextWrapping = TextWrapping.Wrap };
                forget.PrimaryButtonText = "Forget draft";
                if (await forget.ShowAsync() == ContentDialogResult.Primary && IsCurrentSavePointPage(tab, page))
                    store.Forget(page);
                return;
            }
            if (result != ContentDialogResult.Primary) return;
            var selected = choices.Where(choice => choice.Box.IsChecked == true).Select(choice => choice.Field).ToArray();
            if (selected.Length == 0) return;
            if (save)
            {
                await store.WriteAsync(page, selected);
                ShowSavePointBanner("Draft saved", "Next time, Save draft updates these fields in one click.");
            }
            else
            {
                var count = await ApplySavePointAsync(tab.Engine, page, selected);
                await SavePointNoticeAsync(root, "Restore saved draft", count == 0
                    ? "No matching fields were empty. Nothing was changed."
                    : $"Restored {count} of {selected.Length} selected fields. Review the page before submitting.");
            }
        }
        catch (Exception ex)
        {
            // Draft values, field names, and page addresses must never enter diagnostics.
            Diagnostics.Log("SavePoint", $"Draft operation unavailable ({ex.GetType().Name})");
            await SavePointNoticeAsync(root, "Save Point", "Meridian couldn’t complete this draft operation.");
        }
        finally { _savePointOpen = false; }
    }

    internal static (SavePointField[] Fields, bool Changed) MergeQuickSave(
        SavePointField[] saved, SavePointField[] current)
    {
        var eligible = current.Where(SavePoint.Valid).DistinctBy(field => field.Key).ToDictionary(field => field.Key);
        var merged = saved.Select(field => eligible.GetValueOrDefault(field.Key) ?? field).ToArray();
        return (merged, !merged.SequenceEqual(saved));
    }

    private int _savePointBannerVersion;

    private async void ShowSavePointBanner(string title, string message)
    {
        var version = ++_savePointBannerVersion;
        SavePointBanner.Title = title;
        SavePointBanner.Message = message;
        SavePointBanner.IsOpen = true;
        await Task.Delay(3500);
        if (version == _savePointBannerVersion) SavePointBanner.IsOpen = false;
    }

    private bool IsCurrentSavePointPage(BrowserTab tab, Uri page) =>
        ReferenceEquals(ActiveTab, tab) && !tab.Engine.State.IsLoading &&
        string.Equals(tab.Engine.State.Uri?.AbsoluteUri, page.AbsoluteUri, StringComparison.Ordinal);

    private ContentDialog NewSavePointDialog(XamlRoot root, string title) =>
        new() { XamlRoot = root, RequestedTheme = RootGrid.ActualTheme, Title = title, CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close };

    private async Task SavePointNoticeAsync(XamlRoot root, string title, string message)
    {
        var dialog = NewSavePointDialog(root, title);
        dialog.CloseButtonText = "OK";
        dialog.Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        await dialog.ShowAsync();
    }

    internal static async Task<SavePointField[]> CaptureSavePointAsync(IBrowserTabEngine engine, Uri page)
    {
        var json = await engine.ExecuteScriptAsync(SavePoint.ReadScript(page));
        if (json.Length > 1200000) return [];
        return (JsonSerializer.Deserialize<SavePointField[]>(json, SavePointJson) ?? [])
            .Where(SavePoint.Valid).DistinctBy(field => field.Key).Take(SavePoint.MaxFields).ToArray();
    }

    internal static async Task<int> ApplySavePointAsync(IBrowserTabEngine engine, Uri page, SavePointField[] fields)
    {
        var json = await engine.ExecuteScriptAsync(SavePoint.RestoreScript(page, fields));
        return int.TryParse(json, out var count) && count >= 0 && count <= fields.Length ? count : 0;
    }
}
