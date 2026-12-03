using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using DeskManager.Helpers;

namespace DeskManager.Windows;

public partial class DrawingOverlay : Window
{
    public DrawingOverlay()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Win32Helper.MakeClickThrough(new WindowInteropHelper(this).Handle);
    }

    public void BeginDraw()
    {
        (Left, Top) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop);
        (Width, Height) = (SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        SelectRect.Width = SelectRect.Height = 0;
        Show();
    }

    /// Converts physical pixels to the units WPF windows are placed in.
    public Rect ToRect(Win32Helper.POINT a, Win32Helper.POINT b)
    {
        double scale = PresentationSource.FromVisual(this)?.CompositionTarget.TransformFromDevice.M11 ?? 1;
        return new Rect(new Point(a.X * scale, a.Y * scale), new Point(b.X * scale, b.Y * scale));
    }

    public void UpdateDraw(Rect rect)
    {
        Canvas.SetLeft(SelectRect, rect.X - Left);
        Canvas.SetTop(SelectRect, rect.Y - Top);
        (SelectRect.Width, SelectRect.Height) = (rect.Width, rect.Height);
    }
}
