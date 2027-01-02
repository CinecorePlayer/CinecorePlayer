using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace CinecoreMac;

// Campionamento della preview decodificata. Luma codificata a 8 bit, non luminanza HDR.
internal sealed class PhotoHistogram : Control
{
    private readonly int[] bins = new int[128];
    private int peak;
    public PhotoHistogram() { Height = 115; IsHitTestVisible = false; }

    internal unsafe void Read(Bitmap? source)
    {
        Array.Clear(bins); peak = 0;
        if (source != null && source.Format is { } fmt && fmt.BitsPerPixel == 32)
        {
            if (source is WriteableBitmap writable)
            {
                using var fb = writable.Lock();
                int step = Math.Max(1,Math.Max(fb.Size.Width,fb.Size.Height)/320);
                for (int y=0;y<fb.Size.Height;y+=step)
                for (int x=0;x<fb.Size.Width;x+=step)
                {
                    byte* pixel = (byte*)fb.Address + y*fb.RowBytes + x*4;
                    if (pixel[3] == 0) continue;
                    int bin = (54*pixel[2]+183*pixel[1]+19*pixel[0]) >> 9;
                    peak=Math.Max(peak,++bins[bin]);
                }
                Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
                return;
            }
            var size = source.PixelSize;
            double f = Math.Min(1,320d / Math.Max(size.Width,size.Height));
            int w = Math.Max(1,(int)(size.Width*f)), h = Math.Max(1,(int)(size.Height*f));
            using var small = source.CreateScaledBitmap(new PixelSize(w,h),BitmapInterpolationMode.LowQuality);
            var pixels = new byte[w*h*4];
            fixed(byte* ptr = pixels) small.CopyPixels(new PixelRect(0,0,w,h),(IntPtr)ptr,pixels.Length,w*4);
            bool rgb = small.Format == Avalonia.Platform.PixelFormat.Rgba8888;
            for (int i=0; i<pixels.Length; i+=4)
            {
                if (pixels[i+3]==0) continue;
                int y = (54*pixels[i+(rgb?0:2)]+183*pixels[i+1]+19*pixels[i+(rgb?2:0)]) >> 9;
                peak = Math.Max(peak,++bins[y]);
            }
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
    }

    public override void Render(DrawingContext dc)
    {
        if (peak == 0) return;
        var grid = new Pen(new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Text,38)),1);
        var edge = new Pen(PhotoUi.Ink,1.35);
        double h=Bounds.Height-4,w=Bounds.Width;
        for(int i=0;i<5;i++) dc.DrawLine(grid,new Point(0,h*i/4+2),new Point(w,h*i/4+2));
        var geo=new StreamGeometry();
        using(var path=geo.Open())
        {
            path.BeginFigure(new Point(0,h+2),true);
            for(int i=0;i<bins.Length;i++) path.LineTo(new Point(w*i/127,2+h*(1-bins[i]/(double)peak)));
            path.LineTo(new Point(w,h+2));path.EndFigure(false);
        }
        dc.DrawGeometry(new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Text,44)),edge,geo);
    }
}
