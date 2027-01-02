using System.Diagnostics;
using System.Numerics;
using FutureFrame.Core;
using FutureFrame.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FutureFrame.Rendering;

/// <summary>
/// Measures on the GPU how much changed since the last frame and discards captures that only repeat it
/// (see <see cref="RepeatedFrameDetector"/>). Runs only while the cursor is visible: games that hide it, and videos in
/// full screen, have no such extra captures and pay nothing.
/// </summary>
public sealed class RepeatedFrameFilter : IDisposable
{
    private struct Constants
    {
        public Vector4 OutSize;
        public Vector4 Cursor;
    }

    /// <summary>Half size in pixels of the area around the cursor that is not compared (covers large cursors).</summary>
    private const int CursorMargin = 72;

    private readonly GpuContext _gpu;
    private readonly ID3D11Query _query;
    private readonly ID3D11PixelShader _shader;
    private readonly RepeatedFrameDetector _detector = new();
    private RenderTexture? _target;
    private POINT _position;
    private (int Left, int Top, int Right, int Bottom) _acceptedArea; // where the cursor of the previous frame can be

    public RepeatedFrameFilter(GpuContext gpu)
    {
        _gpu = gpu;
        _query = gpu.Device.CreateQuery(new QueryDescription { QueryType = QueryType.Occlusion });
        _shader = gpu.GetPixelShader("FrameChange.hlsl", "PSFrameChange");
    }

    /// <summary>True when <paramref name="incoming"/> brings nothing new over <paramref name="previous"/>.</summary>
    public bool ShouldSkip(IntPtr hwnd, RenderTexture? previous, RenderTexture incoming)
    {
        var last = _position;
        bool visible = Native.TryGetVisibleCursor(out var position);
        _position = position;
        var (left, top) = (Math.Min(last.X, position.X), Math.Min(last.Y, position.Y));
        var (right, bottom) = (Math.Max(last.X, position.X), Math.Max(last.Y, position.Y));

        if (visible && previous != null && previous.Matches(incoming.Width, incoming.Height, incoming.Format) &&
            Native.TryGetClientScreenRect(hwnd, out var client))
        {
            var area = new Vector4(
                (Math.Min(left, _acceptedArea.Left) - client.Left - CursorMargin) / (float)incoming.Width,
                (Math.Min(top, _acceptedArea.Top) - client.Top - CursorMargin) / (float)incoming.Height,
                (Math.Max(right, _acceptedArea.Right) - client.Left + CursorMargin) / (float)incoming.Width,
                (Math.Max(bottom, _acceptedArea.Bottom) - client.Top + CursorMargin) / (float)incoming.Height);

            if (CountChangedBlocks(previous, incoming, area) is { } changed &&
                _detector.ShouldSkip(changed, Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency))
                return true;
        }

        _acceptedArea = (left, top, right, bottom);
        return false;
    }

    /// <summary>
    /// Number of 4x4 blocks that differ outside <paramref name="ignored"/> (UV: left, top, right, bottom), or null when
    /// the GPU is too busy to answer in time.
    /// </summary>
    public unsafe long? CountChangedBlocks(RenderTexture previous, RenderTexture incoming, Vector4 ignored, double timeoutMs = 4)
    {
        var target = RenderTexture.Ensure(ref _target, _gpu.Device, (incoming.Width + 3) / 4, (incoming.Height + 3) / 4, Format.R8_UNorm);
        var constants = new Constants
        {
            OutSize = new Vector4(target.Width, target.Height, 1f / target.Width, 1f / target.Height),
            Cursor = ignored,
        };
        _gpu.Context.Begin(_query);
        _gpu.Draw(_shader, target.Rtv, new Viewport(0, 0, target.Width, target.Height), constants, previous.Srv, incoming.Srv);
        _gpu.Context.End(_query);
        _gpu.Context.Flush();

        ulong drawn = 0;
        long start = Stopwatch.GetTimestamp();
        while (_gpu.Context.GetData(_query, (IntPtr)(&drawn), sizeof(ulong), AsyncGetDataFlags.DoNotFlush).Code != 0)
        {
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > timeoutMs) return null;
            Thread.SpinWait(32);
        }
        return (long)drawn;
    }

    public void Dispose()
    {
        _query.Dispose();
        _target?.Dispose();
    }
}
