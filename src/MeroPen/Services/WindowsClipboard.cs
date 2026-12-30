using System.Runtime.InteropServices;
using DrawingBitmap = System.Drawing.Bitmap;

namespace MeroPen.Services;

public static class WindowsClipboard
{
    private const uint CfDib = 8;
    private const uint GmemMoveable = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    public static void SetPngImage(byte[] pngBytes)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Image clipboard is currently implemented for Windows.");

        byte[] dibBytes;
        using (var pngStream = new MemoryStream(pngBytes))
        using (var bitmap = new DrawingBitmap(pngStream))
        using (var bmpStream = new MemoryStream())
        {
            bitmap.Save(bmpStream, System.Drawing.Imaging.ImageFormat.Bmp);
            var bmp = bmpStream.ToArray();
            const int fileHeaderLength = 14;
            if (bmp.Length <= fileHeaderLength)
                throw new InvalidOperationException("Could not encode clipboard image.");
            dibBytes = new byte[bmp.Length - fileHeaderLength];
            Buffer.BlockCopy(bmp, fileHeaderLength, dibBytes, 0, dibBytes.Length);
        }

        var pngFormat = RegisterClipboardFormat("PNG");
        var opened = false;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                opened = true;
                break;
            }
            Thread.Sleep(25);
        }

        if (!opened)
            throw new InvalidOperationException("Clipboard is busy.");

        try
        {
            EmptyClipboard();
            SetClipboardBytes(CfDib, dibBytes);
            if (pngFormat != 0)
                SetClipboardBytes(pngFormat, pngBytes);
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static void SetClipboardBytes(uint format, byte[] data)
    {
        var handle = GlobalAlloc(GmemMoveable, (UIntPtr)data.Length);
        if (handle == IntPtr.Zero)
            throw new OutOfMemoryException("Clipboard allocation failed.");
        var target = GlobalLock(handle);
        if (target == IntPtr.Zero)
        {
            GlobalFree(handle);
            throw new InvalidOperationException("Clipboard lock failed.");
        }
        try
        {
            Marshal.Copy(data, 0, target, data.Length);
        }
        finally
        {
            GlobalUnlock(handle);
        }

        if (SetClipboardData(format, handle) == IntPtr.Zero)
        {
            GlobalFree(handle);
        }
    }
}
