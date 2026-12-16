using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace FutureFrame.Capture;

/// <summary>
/// Bridges Windows.Graphics.Capture (WinRT) and Direct3D 11 (Vortice) using the documented COM interop
/// interfaces. Implemented with raw vtable calls so it does not depend on any specific CsWinRT helper.
/// </summary>
internal static unsafe class CaptureInterop
{
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IGraphicsCaptureSession5 = new("67c0ea62-1f85-5061-925a-239be0ac09cb");

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    public static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd) => CreateItem(hwnd, forMonitor: false);

    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmonitor) => CreateItem(hmonitor, forMonitor: true);

    private static GraphicsCaptureItem CreateItem(IntPtr handle, bool forMonitor)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out IntPtr hstr));
        IntPtr interop = IntPtr.Zero;
        try
        {
            Guid iid = IID_IGraphicsCaptureItemInterop;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hstr, ref iid, out interop));

            // IGraphicsCaptureItemInterop : IUnknown { CreateForWindow (slot 3); CreateForMonitor (slot 4); }
            void** vtbl = *(void***)interop;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtbl[forMonitor ? 4 : 3];
            Guid itemIid = IID_IGraphicsCaptureItem;
            IntPtr itemPtr;
            Marshal.ThrowExceptionForHR(create(interop, handle, &itemIid, &itemPtr));
            try
            {
                return GraphicsCaptureItem.FromAbi(itemPtr);
            }
            finally
            {
                Marshal.Release(itemPtr);
            }
        }
        finally
        {
            if (interop != IntPtr.Zero) Marshal.Release(interop);
            WindowsDeleteString(hstr);
        }
    }

    /// <summary>Wraps a D3D11 device as a WinRT IDirect3DDevice (needed by the capture frame pool).</summary>
    public static IDirect3DDevice CreateDirect3DDevice(ID3D11Device device)
    {
        using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr inspectable));
        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            Marshal.Release(inspectable);
        }
    }

    /// <summary>Gets the underlying ID3D11Texture2D of a captured WinRT surface. Caller disposes the result.</summary>
    public static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        IntPtr surfacePtr = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        IntPtr access = IntPtr.Zero;
        try
        {
            Guid accessIid = IID_IDirect3DDxgiInterfaceAccess;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfacePtr, in accessIid, out access));

            // IDirect3DDxgiInterfaceAccess : IUnknown { GetInterface (slot 3); }
            void** vtbl = *(void***)access;
            var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[3];
            Guid texIid = IID_ID3D11Texture2D;
            IntPtr texPtr;
            Marshal.ThrowExceptionForHR(getInterface(access, &texIid, &texPtr));
            return new ID3D11Texture2D(texPtr);
        }
        finally
        {
            if (access != IntPtr.Zero) Marshal.Release(access);
            Marshal.Release(surfacePtr);
        }
    }

    /// <summary>
    /// Calls IGraphicsCaptureSession5::put_MinUpdateInterval via raw COM interop so Windows 11 24H2/26H2+
    /// delivers captured frames above 60 FPS (matching the game's true frame rate) even on older WinRT SDK projections.
    /// </summary>
    public static bool TrySetMinUpdateInterval(GraphicsCaptureSession session, TimeSpan interval)
    {
        IntPtr sessionPtr = MarshalInspectable<GraphicsCaptureSession>.FromManaged(session);
        IntPtr s5 = IntPtr.Zero;
        try
        {
            Guid iid = IID_IGraphicsCaptureSession5;
            if (Marshal.QueryInterface(sessionPtr, in iid, out s5) != 0 || s5 == IntPtr.Zero)
                return false;

            // IGraphicsCaptureSession5 : IInspectable (slots 0..5) { get_MinUpdateInterval (slot 6); put_MinUpdateInterval (slot 7); }
            void** vtbl = *(void***)s5;
            var putMinInterval = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)vtbl[7];
            int hr = putMinInterval(s5, interval.Ticks);
            if (hr != 0 && interval.Ticks == 0)
                hr = putMinInterval(s5, 1); // fallback to 100ns if 0 is rejected
            return hr == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (s5 != IntPtr.Zero) Marshal.Release(s5);
            if (sessionPtr != IntPtr.Zero) Marshal.Release(sessionPtr);
        }
    }
}
