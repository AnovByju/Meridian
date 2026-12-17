using Meridian.Core.Engine;
using Microsoft.Web.WebView2.Core;

namespace Meridian.Shell.Engine;

public sealed partial class WebView2TabEngine
{
    internal Func<Task<WebView2TabEngine?>>? CreatePopupTabAsync { get; set; }
    internal Action? CloseFailedPopup { get; set; }
    internal event Action? PopupCloseRequested;

    private async void OnPopupRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)) return;
        if (CreatePopupTabAsync is not { } create || !CanHostPopup(uri))
        {
            var request = new NewWindowRequestedEventArgs(uri, NewWindowDisposition.ForegroundTab);
            NewWindowRequested?.Invoke(this, request);
            args.Handled = request.Handled;
            return;
        }

        // Forward the real window request, not just its URL, to preserve
        // the opener. The target must be initialized but never navigated first.
        var deferral = args.GetDeferral();
        WebView2TabEngine? target = null;
        try
        {
            target = await create();
            if (target?._core is { } popup) args.NewWindow = popup;
            args.Handled = true;
        }
        catch (Exception ex)
        {
            args.Handled = true;
            target?.CloseFailedPopup?.Invoke();
            Diagnostics.Log("WARN", $"Could not open renderer popup: {ex.GetType().Name}");
        }
        finally { deferral.Complete(); }
    }

    internal static bool CanHostPopup(Uri uri) =>
        uri.Scheme is "https" or "http" || uri.AbsoluteUri.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
}
