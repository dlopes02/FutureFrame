using FutureFrame.Interop;

namespace FutureFrame.Services;

/// <summary>
/// Tracks global cursor changes (hidden system cursor, ClipCursor) so they can always be undone,
/// even from crash handlers. Thread-safe.
/// </summary>
public static class CursorGuard
{
    private static readonly object Lock = new();
    private static bool _hidden;
    private static bool _magInitialized;
    private static bool _clipped;

    public static void HideSystemCursor()
    {
        lock (Lock)
        {
            if (_hidden) return;
            try
            {
                if (!_magInitialized) _magInitialized = Native.MagInitialize();
                if (_magInitialized && Native.MagShowSystemCursor(false)) _hidden = true;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }

    public static void ShowSystemCursor()
    {
        lock (Lock)
        {
            if (_hidden)
            {
                Native.MagShowSystemCursor(true);
                _hidden = false;
            }
            if (_magInitialized)
            {
                Native.MagUninitialize();
                _magInitialized = false;
            }
        }
    }

    internal static void Clip(RECT rect)
    {
        lock (Lock)
        {
            Native.ClipCursor(ref rect);
            _clipped = true;
        }
    }

    public static void Unclip()
    {
        lock (Lock)
        {
            if (!_clipped) return;
            Native.ClipCursorNull(IntPtr.Zero);
            _clipped = false;
        }
    }

    public static void RestoreAll()
    {
        try
        {
            Unclip();
            ShowSystemCursor();
        }
        catch
        {
            // best effort - called from crash handlers
        }
    }
}
