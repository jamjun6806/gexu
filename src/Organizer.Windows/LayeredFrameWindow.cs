using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Organizer.Windows;

public readonly record struct NativeFrameBuffer(nint Address, int Length, int Stride)
{
    // Extend only a verified, uniform gutter in the premultiplied DIB. Never scale glyphs.
    public unsafe void ExtendColumn(int x, int y, int width, int height)
    {
        if (x <= 0 || y < 0 || width < 0 || height < 0 || Stride <= 0 ||
            x + (long)width > Stride / 4 || y + (long)height > Length / Stride)
            throw new ArgumentOutOfRangeException(nameof(width));
        for (var row = y; row < y + height; row++)
        {
            var start = (uint*)(Address + row * Stride) + x;
            new Span<uint>(start, width).Fill(start[-1]);
        }
    }

    public unsafe void ExtendRow(int y, int width, int height)
    {
        if (y <= 0 || width < 0 || height < 0 || Stride <= 0 ||
            width > Stride / 4 || y + (long)height > Length / Stride)
            throw new ArgumentOutOfRangeException(nameof(height));
        var line = new ReadOnlySpan<byte>((void*)(Address + (y - 1) * Stride), width * 4);
        for (var row = y; row < y + height; row++)
            line.CopyTo(new Span<byte>((void*)(Address + row * Stride), line.Length));
    }
}

/// <summary>A noninteractive, owned presentation surface. Position and fresh pixels are submitted together.</summary>
public sealed class LayeredFrameWindow : NativeWindow, IDisposable
{
    private nint _dc, _bitmap, _previousBitmap, _bits;
    private Size _size;
    private bool _shown;
    private readonly nint _above;
    public LayeredFrameWindow(nint owner)
    {
        if (NativeMethods.GetWindowThreadProcessId(owner, out var process) != GetCurrentThreadId() || process != Environment.ProcessId)
            throw new InvalidOperationException("Presentation requires an owned window on this thread.");
        _above = NativeMethods.GetWindow(owner, 3);
        CreateHandle(new CreateParams { Caption = "", Parent = owner, Style = unchecked((int)0x80000000),
            ExStyle = 0x080800A0 }); // NOACTIVATE | LAYERED | TOOLWINDOW | TRANSPARENT
        _dc = CreateCompatibleDC(0);
        if (_dc == 0) { DestroyHandle(); throw new Win32Exception(); }
    }
    public void Present(Rectangle bounds, Action<NativeFrameBuffer> copyPixels)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) throw new ArgumentException("Frame dimensions must be positive.");
        if (_size.Width < bounds.Width || _size.Height < bounds.Height)
        {
            FreeBitmap();
            var capacity = new Size(checked((bounds.Width + 63) / 64 * 64), checked((bounds.Height + 63) / 64 * 64));
            var info = new BitmapInfo { Size = 40, Width = capacity.Width, Height = -capacity.Height, Planes = 1, BitCount = 32 };
            _bitmap = CreateDIBSection(_dc, ref info, 0, out _bits, 0, 0);
            if (_bitmap == 0) throw new Win32Exception();
            _previousBitmap = SelectObject(_dc, _bitmap); _size = capacity;
        }
        copyPixels(new(_bits, checked(_size.Width * _size.Height * 4), checked(_size.Width * 4)));
        var position = new NativeMethods.POINT { X = bounds.X, Y = bounds.Y };
        var size = new NativeMethods.POINT { X = bounds.Width, Y = bounds.Height };
        var origin = new NativeMethods.POINT();
        var blend = new Blend { Alpha = 255, Format = 1 };
        if (!UpdateLayeredWindow(Handle, 0, ref position, ref size, _dc, ref origin, 0, ref blend, 2))
            throw new Win32Exception();
        if (!_shown)
        {
            if (!NativeMethods.SetWindowPos(Handle, _above, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002 | 0x0040))
                throw new Win32Exception();
            _shown = true;
        }
    }
    public uint ReadPixel(int x, int y)
    {
        if (_bits == 0 || x < 0 || y < 0 || x >= _size.Width || y >= _size.Height) throw new ArgumentOutOfRangeException();
        return unchecked((uint)Marshal.ReadInt32(_bits, checked((y * _size.Width + x) * 4)));
    }
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0084) { message.Result = -1; return; } // HTTRANSPARENT
        if (message.Msg == 0x0021) { message.Result = 3; return; } // MA_NOACTIVATE
        base.WndProc(ref message);
    }
    private void FreeBitmap()
    {
        if (_bitmap == 0) return;
        SelectObject(_dc, _previousBitmap); DeleteObject(_bitmap);
        _bitmap = _bits = _previousBitmap = 0; _size = default;
    }
    public void Dispose()
    {
        if (Handle != 0) DestroyHandle();
        FreeBitmap(); if (_dc != 0) { DeleteDC(_dc); _dc = 0; }
        GC.SuppressFinalize(this);
    }
    [StructLayout(LayoutKind.Sequential)] private struct Blend { internal byte Operation, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    { internal uint Size; internal int Width, Height; internal ushort Planes, BitCount; internal uint Compression, ImageSize; internal int Xppm, Yppm; internal uint Used, Important; }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint source);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(nint window, nint destination, ref NativeMethods.POINT point,
        ref NativeMethods.POINT size, nint source, ref NativeMethods.POINT sourcePoint, uint color, ref Blend blend, uint flags);
}
