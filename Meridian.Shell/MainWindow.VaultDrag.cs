using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Meridian.Shell;

public sealed partial class MainWindow
{
    private bool _vaultDragExposesPage;

    private bool ExposePageForVaultFileDrag()
    {
        if (!IsVaultListOpen || !ReferenceEquals(VaultHost.Child, _vaultDesk)) return false;
        VaultMotion.Cancel();
        _vaultDragExposesPage = true;
        // Do not collapse or reparent the source tile during the native OLE drag.
        // The desk disappears visually and from hit testing, while its source stays loaded.
        VaultOutsideSurface.Opacity = 0;
        VaultOutsideSurface.IsHitTestVisible = false;
        VaultWindowFrame.IsHitTestVisible = false;
        VaultWindowFrame.Opacity = 0;
        return true;
    }

    private void RestoreAfterVaultFileDrag(DataPackageOperation result)
    {
        if (!_vaultDragExposesPage || VaultHost is null) return;
        _vaultDragExposesPage = false;
        VaultWindowFrame.Opacity = 1;
        VaultOutsideSurface.Opacity = 1;
        VaultOutsideSurface.IsHitTestVisible = IsVaultListOpen;
        VaultWindowFrame.IsHitTestVisible = IsVaultListOpen;
        if ((result & DataPackageOperation.Copy) != 0 && IsDropOverVaultWebPage())
            CloseVaultList();
    }

    private bool IsDropOverVaultWebPage()
    {
        if (ActiveTab?.Engine.Surface is not FrameworkElement { IsLoaded: true, Visibility: Visibility.Visible } page ||
            page.ActualWidth <= 1 || page.ActualHeight <= 1 ||
            RootGrid.XamlRoot is not { RasterizationScale: > 0 } root ||
            !GetCursorPos(out var cursor))
            return false;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        // Don't treat an overlapping Explorer/Adobe window as the webpage just
        // because its screen coordinates happen to be inside Meridian's bounds.
        var front = VaultWindowFromPoint(cursor);
        if (front == 0 || VaultGetAncestor(front, 2) != hwnd || !ScreenToClient(hwnd, ref cursor)) return false;
        try
        {
            var client = new Point(cursor.X / root.RasterizationScale, cursor.Y / root.RasterizationScale);
            var local = RootGrid.TransformToVisual(page).TransformPoint(client);
            return local.X >= 0 && local.Y >= 0 && local.X < page.ActualWidth && local.Y < page.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static extern nint VaultWindowFromPoint(POINT point);

    [DllImport("user32.dll", EntryPoint = "GetAncestor")]
    private static extern nint VaultGetAncestor(nint hwnd, uint flags);

    internal bool RevealVaultPageForDragForTest() => ExposePageForVaultFileDrag();
    internal bool VaultWebPageExposedForDragForTest =>
        _vaultDragExposesPage && IsVaultListOpen && VaultWindowFrame.Opacity == 0 && !VaultWindowFrame.IsHitTestVisible && !VaultOutsideSurface.IsHitTestVisible;
    internal bool RestoreVaultAfterCancelForTest()
    {
        RestoreAfterVaultFileDrag(DataPackageOperation.None);
        return !_vaultDragExposesPage && IsVaultListOpen && VaultWindowFrame.Opacity == 1 && VaultWindowFrame.IsHitTestVisible && VaultOutsideSurface.IsHitTestVisible;
    }
}
