using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskManager.Services;

namespace DeskManager.Helpers;

/// Loads shell icons and thumbnails off the UI thread.
public static class IconHelper
{
    private static readonly BlockingCollection<Action> Queue = [];

    static IconHelper()
    {
        var thread = new Thread(() => { foreach (var job in Queue.GetConsumingEnumerable()) job(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public static void Load(string path, int pixels, string tint, int strength, CancellationToken cancel, Action<ImageSource> done, bool square = false)
    {
        var dispatcher = Application.Current.Dispatcher;
        Queue.Add(() =>
        {
            if (cancel.IsCancellationRequested) return;
            var image = GetImage(path, pixels);
            if (image == null) return;
            if (square) image = CutSquare(path, image, pixels);
            if (tint != "") image = Tint(image, ThemeService.Parse(tint), strength);
            image.Freeze();
            dispatcher.BeginInvoke(() => done(image));
        });
    }

    private static BitmapSource? GetImage(string path, int pixels)
    {
        if (path.Length == 1) return DrawSymbol(path, pixels);
        if (path.Split('|') is [var file, var number]) return GetWindowsIcon(file, int.Parse(number), pixels);

        var hbitmap = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
            if (factory.GetImage(new SIZE { cx = pixels, cy = pixels }, 0, out hbitmap) != 0) return null;
            return Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
        }
    }

    /// Previews of pictures get the same shape as icons.
    private static BitmapSource CutSquare(string path, BitmapSource image, int pixels)
    {
        int shorter = Math.Min(image.PixelWidth, image.PixelHeight), longer = Math.Max(image.PixelWidth, image.PixelHeight);
        if (longer - shorter < 2) return image;

        image = GetImage(path, pixels * Math.Min(4, (int)Math.Ceiling((double)longer / shorter))) ?? image;
        int side = Math.Min(image.PixelWidth, image.PixelHeight);
        return new CroppedBitmap(image, new Int32Rect((image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side));
    }

    private static BitmapSource DrawSymbol(string glyph, int pixels)
    {
        var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets"), pixels * 0.56, Brushes.White, 1);
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRoundedRectangle(ThemeService.Brush("#4C7FD9"), null, new Rect(0, 0, pixels, pixels), pixels * 0.2, pixels * 0.2);
            draw.DrawText(text, new Point((pixels - text.Width) / 2, (pixels - text.Height) / 2));
        }
        var image = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        return image;
    }

    private static BitmapSource? GetWindowsIcon(string file, int index, int pixels)
    {
        if (PrivateExtractIcons(file, index, pixels, pixels, out var icon, out _, 1, 0) != 1 || icon == IntPtr.Zero) return null;
        try { return Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
        finally { DestroyIcon(icon); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, out IntPtr icon, out uint id, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private static BitmapSource Tint(BitmapSource source, Color color, int strength)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        GridContent.Tint(pixels, color.R, color.G, color.B, strength);
        return BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr ctx,
        [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);
}
