using System.Runtime.CompilerServices;
using System.Text.Json;
using Meridian.Core.Engine;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    internal const string AutomaticDraftsSetting = "automatic_form_drafts";
    private static readonly JsonSerializerOptions SavePointJson = new(JsonSerializerDefaults.Web);
    private DispatcherQueueTimer? _draftRetentionTimer;
    private readonly ConditionalWeakTable<BrowserTab, AutomaticDraftState> _automaticDraftStates = new();
    private DispatcherQueueTimer? _automaticDraftTimer;
    private bool _automaticDraftBusy;
    private bool _automaticDraftDiscarding;
    private bool _automaticDraftClosed;
    private bool _automaticDraftEnabled;

    private sealed class AutomaticDraftState
    {
        public AutomaticDraftState() { }
        public string Page = "";
        public int RecoveryAttempts;
        public SavedCheckpoint? Previous;
        public bool Read;
        public SavePointField[] LastEdits = [];
    }

    private void InitializeAutomaticDrafts()
    {
        SetAutomaticDrafts(Store.GetBoolSetting(AutomaticDraftsSetting, false));
        if (!Store.SafeMode)
        {
            PrivateSessionDirectory.QueueStaleSweep();
            var store = new SavePointStore(Store.RootDir);
            _ = Task.Run(store.PruneExpired);
            _draftRetentionTimer = DispatcherQueue.CreateTimer();
            _draftRetentionTimer.Interval = TimeSpan.FromMinutes(15);
            _draftRetentionTimer.Tick += (_, _) => _ = Task.Run(store.PruneExpired);
            _draftRetentionTimer.Start();
        }
        Closed += (_, _) =>
        {
            _draftRetentionTimer?.Stop();
            _automaticDraftClosed = true;
            _automaticDraftTimer?.Stop();
        };
    }

    internal void SetAutomaticDraftsForProfile(bool enabled)
    {
        SetAutomaticDrafts(enabled);
        if (!WorkspaceWindows.TryGetValue(ProfileId, out var windows)) return;
        foreach (var window in windows)
            if (!ReferenceEquals(window, this)) window.SetAutomaticDrafts(enabled);
    }

    internal void SetAutomaticDrafts(bool enabled)
    {
        _automaticDraftEnabled = enabled && !Store.SafeMode;
        if (!_automaticDraftEnabled)
        {
            _automaticDraftStates.Clear();
            _automaticDraftTimer?.Stop();
            return;
        }

        if (_automaticDraftTimer is null)
        {
            _automaticDraftTimer = DispatcherQueue.CreateTimer();
            _automaticDraftTimer.Interval = TimeSpan.FromSeconds(2);
            _automaticDraftTimer.Tick += async (_, _) => await CheckAutomaticDraftAsync();
        }
        _automaticDraftTimer.Start();
    }

    private async Task CheckAutomaticDraftAsync()
    {
        if (_automaticDraftClosed || !_automaticDraftEnabled || _automaticDraftBusy || _automaticDraftDiscarding || ActiveTab is not { } tab ||
            tab.Engine.State.Uri is not { } page || !SavePoint.Supports(page) || tab.Engine.State.IsLoading) return;
        _automaticDraftBusy = true;
        try
        {
            var state = _automaticDraftStates.GetOrCreateValue(tab);
            if (state.Page != page.AbsoluteUri)
            {
                _automaticDraftStates.Remove(tab);
                state = _automaticDraftStates.GetOrCreateValue(tab);
                state.Page = page.AbsoluteUri;
            }
            bool Current() => !_automaticDraftClosed && !_automaticDraftDiscarding && _automaticDraftEnabled && ReferenceEquals(ActiveTab, tab) &&
                !tab.Engine.State.IsLoading && tab.Engine.State.Uri?.AbsoluteUri == page.AbsoluteUri &&
                _automaticDraftStates.TryGetValue(tab, out var current) && ReferenceEquals(current, state);

            var store = new SavePointStore(Store.RootDir);
            if (!state.Read)
            {
                // Reset any observer left from when this feature was previously enabled.
                await tab.Engine.ExecuteScriptAsync(SavePoint.ForgetScript(page));
                if (!Current()) return;
                state.Previous = await store.ReadAsync(page);
                state.Read = true;
            }
            if (!Current()) return;

            // This also arms trusted-input observation for the current document.
            var edits = await CaptureSavePointAsync(tab.Engine, page, automatic: true);
            if (!Current()) return;
            if (edits.Length > 0)
            {
                state.RecoveryAttempts = 6;
                if (edits.SequenceEqual(state.LastEdits)) return;
                var prior = state.Previous?.Fields ?? [];
                var updated = MergeAutomaticDraft(prior, edits);
                if (updated.SequenceEqual(prior)) { state.LastEdits = edits; return; }
                // Read the latest local revision before writing; another window may be using this page.
                var latest = await store.ReadAsync(page);
                if (!Current()) return;
                prior = latest?.Fields ?? [];
                updated = MergeAutomaticDraft(prior, edits);
                if (updated.SequenceEqual(prior)) { state.LastEdits = edits; return; }
                if (updated.Length == 0)
                    store.Forget(page);
                else
                    await store.WriteAsync(page, updated);
                state.Previous = updated.Length == 0 ? null : await store.ReadAsync(page);
                state.LastEdits = edits;
            }
            else if (state.RecoveryAttempts < 6 && state.Previous is { } saved &&
                     DateTimeOffset.UtcNow - saved.SavedAt is { } age && age >= TimeSpan.Zero && age < SavePointStore.Retention)
            {
                state.RecoveryAttempts++;
                var restored = await ApplySavePointAsync(tab.Engine, page, saved.Fields, automatic: true);
                if (restored > 0) state.RecoveryAttempts = 6;
            }
        }
        catch (Exception ex)
        {
            // Do not log form data or source URLs, even after a storage error.
            Diagnostics.Log("SavePoint", $"Automatic draft unavailable ({ex.GetType().Name})");
            _automaticDraftStates.Remove(tab);
        }
        finally { _automaticDraftBusy = false; }
    }

    internal async Task ForgetCurrentAutomaticDraftAsync(XamlRoot root)
    {
        if (ActiveTab?.Engine.State.Uri is not { } page || !SavePoint.Supports(page)) return;
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Forget this page’s draft?",
            Content = "Remove the draft saved on this PC. Text already on the page won’t change.",
            PrimaryButtonText = "Forget draft", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || ActiveTab is not { } tab ||
            tab.Engine.State.Uri?.AbsoluteUri != page.AbsoluteUri) return;
        _automaticDraftDiscarding = true;
        try
        {
            // Wait for any write already in progress without letting another one start.
            for (var attempt = 0; _automaticDraftBusy && attempt < 100; attempt++) await Task.Delay(30);
            if (_automaticDraftBusy || _automaticDraftClosed || !ReferenceEquals(ActiveTab, tab) ||
                tab.Engine.State.Uri?.AbsoluteUri != page.AbsoluteUri)
                throw new InvalidOperationException("Draft state changed while forgetting.");
            _automaticDraftStates.Remove(tab);
            await tab.Engine.ExecuteScriptAsync(SavePoint.ForgetScript(page));
            var state = _automaticDraftStates.GetOrCreateValue(tab);
            state.Page = page.AbsoluteUri;
            state.Read = true;
            state.RecoveryAttempts = 6;
            new SavePointStore(Store.RootDir).Forget(page);
        }
        catch (Exception ex)
        {
            Diagnostics.Log("SavePoint", $"Could not forget draft ({ex.GetType().Name})");
            var error = new ContentDialog { XamlRoot = root, Title = "Couldn’t forget the draft",
                Content = "Return to the page and try again.", CloseButtonText = "OK" };
            await error.ShowAsync();
        }
        finally { _automaticDraftDiscarding = false; }
    }

    private static SavePointField[] MergeAutomaticDraft(SavePointField[] previous, SavePointField[] edits)
    {
        var result = previous.ToDictionary(field => field.Key);
        foreach (var field in edits)
        {
            if (string.IsNullOrWhiteSpace(field.Value)) result.Remove(field.Key);
            else result[field.Key] = field;
        }
        return result.Values.Take(SavePoint.MaxFields).ToArray();
    }

    internal Task CheckAutomaticDraftForTestAsync() => CheckAutomaticDraftAsync();

    internal static async Task<SavePointField[]> CaptureSavePointAsync(IBrowserTabEngine engine, Uri page, bool automatic = false)
    {
        var json = await engine.ExecuteScriptAsync(SavePoint.ReadScript(page, automatic));
        if (json.Length > 1200000) return [];
        return (JsonSerializer.Deserialize<SavePointField[]>(json, SavePointJson) ?? [])
            .Where(field => automatic ? SavePoint.ValidEdit(field) : SavePoint.Valid(field))
            .DistinctBy(field => field.Key).Take(SavePoint.MaxFields).ToArray();
    }

    internal static async Task<int> ApplySavePointAsync(IBrowserTabEngine engine, Uri page, SavePointField[] fields,
        bool automatic = false)
    {
        var json = await engine.ExecuteScriptAsync(SavePoint.RestoreScript(page, fields, automatic));
        return int.TryParse(json, out var count) && count >= 0 && count <= fields.Length ? count : 0;
    }
}
