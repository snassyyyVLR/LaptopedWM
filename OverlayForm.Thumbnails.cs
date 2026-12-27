using System.Drawing;
using LaptopedWM.Core;

namespace LaptopedWM;

// Overview tiles rendered with DWM live thumbnails (DwmRegisterThumbnail on the overlay HWND)
// instead of per-window Windows.Graphics.Capture sessions. The renderer computes the final tile
// screen rects each frame; the host mirrors them to DWM. Chrome (icon/close button) stays outside
// the inset thumbnail rect (header band), and DWM draws the live content on top of our D2D card.
internal sealed partial class OverlayForm
{
    private DwmThumbnailHost? _dwmThumbs;
    private bool _useDwmThumbnails = true;

    private void SyncDwmThumbnails()
    {
        if (!_useDwmThumbnails || _renderer == null) return;
        try
        {
            _dwmThumbs ??= new DwmThumbnailHost(Handle);
            _dwmThumbs.Sync(_renderer.ThumbnailTargets);
        }
        catch (Exception ex) { Log.Ex("DwmThumbnails.Sync", ex); }
    }

    private void ClearDwmThumbnails()
    {
        try { _dwmThumbs?.Clear(); } catch { }
    }
}
