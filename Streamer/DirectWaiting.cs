using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Avtl;

internal static class DirectWaiting
{
    // Render once per connection, at zero disparity. The encoder expects bottom-up RGBA.
    internal static byte[] Render(int width,int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double scale = Math.Min(width/1920d,height/1088d);
            dc.PushTransform(new TranslateTransform(width/2d,height/2d));
            dc.PushTransform(new ScaleTransform(scale,scale));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(31,32,39)),null,
                new Rect(-420,-135,840,270),32,32);
            void Line(string text,double y,int size,Brush brush)
            {
                var label = new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"),size,brush,1);
                dc.DrawText(label,new Point(-label.Width/2,y));
            }
            Line("ALVR BEAM   /   DIRECT CONNECTED",-92,24,Brushes.Aquamarine);
            Line("Waiting for an app",-42,48,Brushes.White);
            Line("Open a Direct app on your PC or choose one in Streamer.",44,26,Brushes.LightGray);
        }
        var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        int[] eye = new int[width*height];
        bitmap.CopyPixels(eye,width*4,0);
        var stereo = new byte[width*height*8];
        for (int y=0; y<height; y++)
        {
            int row = (height-1-y)*width*8;
            for (int x=0; x<width; x++)
            {
                int color = eye[y*width+x], i = row+x*4;
                stereo[i] = (byte)(color>>16);
                stereo[i+1] = (byte)(color>>8);
                stereo[i+2] = (byte)color;
                stereo[i+3] = 255;
            }
            Buffer.BlockCopy(stereo,row,stereo,row+width*4,width*4);
        }
        return stereo;
    }
}
