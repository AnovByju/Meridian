using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Meridian.Shell;

public sealed partial class SettingsWindow
{
    private static readonly TimeSpan SettingsPaneTransition = MotionTokens.Extended(168);
    private Visual? _settingsPaneFade;
    private Visual? _settingsHeadingMotion;
    private long _settingsMotionRevision;
    private int _settingsPaneMotionStarts;

    private void SelectSettingsPaneFromUser(string pane)
    {
        if (string.Equals(pane, _activePane, StringComparison.Ordinal)) return;
        SelectPane(pane);
        AnimateSettingsPane();
    }

    private void RegisterSettingsButtonMotion() =>
        MotionTokens.AttachWindowButtonFeedback(SettingsRoot, _main.Store);

    private void AnimateSettingsPane()
    {
        if (PaneContentHost.XamlRoot is null || !SettingsAllowsPaneMotion()) return;
        try
        {
            var content = ElementCompositionPreview.GetElementVisual(PaneContentHost);
            var comp = content.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(.22f, 1), new Vector2(.36f, 1));
            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.Duration = SettingsPaneTransition;
            fade.InsertKeyFrame(0, .90f);
            fade.InsertKeyFrame(1, 1, ease);
            fade.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
            var revision = ++_settingsMotionRevision;
            try
            {
                _settingsPaneFade = content;
                content.StartAnimation("Opacity", fade);
                if (PaneContentHost.Children.FirstOrDefault() is TextBlock heading && !heading.IsHitTestVisible)
                {
                    // Only the noninteractive heading moves. Text inputs, buttons,
                    // focus rings, and their click targets stay in their final layout.
                    ElementCompositionPreview.SetIsTranslationEnabled(heading, true);
                    var visual = ElementCompositionPreview.GetElementVisual(heading);
                    _settingsHeadingMotion = visual;
                    visual.Properties.InsertVector3("Translation", Vector3.Zero);
                    var translation = comp.CreateVector3KeyFrameAnimation();
                    translation.Duration = SettingsPaneTransition;
                    translation.InsertKeyFrame(0, new Vector3(0, 3, 0));
                    translation.InsertKeyFrame(1, Vector3.Zero, ease);
                    translation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
                    visual.Properties.StartAnimation("Translation", translation);
                }
                _settingsPaneMotionStarts++;
                batch.Completed += (_, _) => SettingsRoot.DispatcherQueue.TryEnqueue(() =>
                {
                    if (revision == _settingsMotionRevision) ResetSettingsPaneMotion();
                });
            }
            finally { batch.End(); }
        }
        catch { ResetSettingsPaneMotion(); }
    }

    private bool SettingsAllowsPaneMotion() => !_settingsAccessibility.HighContrast && MotionTokens.ShouldAnimate(_main.Store);

    private void ResetSettingsPaneMotion()
    {
        ++_settingsMotionRevision;
        if (_settingsPaneFade is { } content)
        {
            try { content.StopAnimation("Opacity"); content.Opacity = 1; } catch { }
            _settingsPaneFade = null;
        }
        if (_settingsHeadingMotion is { } heading)
        {
            try
            {
                heading.Properties.StopAnimation("Translation");
                heading.Properties.InsertVector3("Translation", Vector3.Zero);
            }
            catch { }
            _settingsHeadingMotion = null;
        }
    }
}
