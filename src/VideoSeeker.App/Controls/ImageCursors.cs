using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoSeeker.App.Controls;

public enum ImageCursor
{
    /// <summary>Lupa con «+»: la rueda amplía (imagen entera, Ctrl pulsado).</summary>
    ZoomIn,
    /// <summary>Mano abierta: se puede arrastrar (imagen ampliada, Ctrl pulsado).</summary>
    Grab,
    /// <summary>Mano cerrada: arrastrando la imagen.</summary>
    Grabbing,
}

/// <summary>
/// Los cursores de la imagen ampliada, dibujados aquí (blancos con borde negro, como la flecha de Windows) al tamaño de
/// cursor que toca con el DPI de la pantalla. Se crean la primera vez que se piden y se guardan.
/// </summary>
public static partial class ImageCursors
{
    private const double Design = 32;
    private static readonly Dictionary<(ImageCursor, int), nint> Cache = [];

    public static nint Get(ImageCursor kind, nint hwnd)
    {
        var dpi = hwnd != 0 ? GetDpiForWindow(hwnd) : 96u;
        var size = (int)Math.Round(Design * (dpi == 0 ? 96 : dpi) / 96.0);
        if (Cache.TryGetValue((kind, size), out var cursor))
            return cursor;
        try
        {
            cursor = Create(kind, size);
        }
        catch (Exception)
        {
            cursor = 0;
        }
        Cache[(kind, size)] = cursor;
        return cursor;
    }

    private static nint Create(ImageCursor kind, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / Design, size / Design));
            var outline = new Pen(Brushes.Black, 1.4) { LineJoin = PenLineJoin.Round };
            switch (kind)
            {
                case ImageCursor.ZoomIn:
                    // El cristal, un poco blanco para verse sobre cualquier imagen; el aro, el mango y el «+», blancos.
                    var lens = new EllipseGeometry(new Point(13, 13), 7.6, 7.6);
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), null, lens);
                    var ring = new EllipseGeometry(new Point(13, 13), 8.6, 8.6).GetWidenedPathGeometry(new Pen(Brushes.White, 2.6));
                    var handle = new RectangleGeometry(new Rect(0, -2.2, 10.5, 4.4), 2.2, 2.2,
                        new TransformGroup { Children = { new RotateTransform(45), new TranslateTransform(18.5, 18.5) } });
                    var plus = Union(new RectangleGeometry(new Rect(9, 12, 8, 2)), new RectangleGeometry(new Rect(12, 9, 2, 8)));
                    dc.DrawGeometry(Brushes.White, outline, Union(Union(ring, handle), plus));
                    break;
                case ImageCursor.Grab:
                    dc.DrawGeometry(Brushes.White, outline, Hand(open: true));
                    break;
                case ImageCursor.Grabbing:
                    dc.DrawGeometry(Brushes.White, outline, Hand(open: false));
                    break;
            }
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        // Los iconos de Windows llevan el alfa sin premultiplicar.
        var straight = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[size * size * 4];
        straight.CopyPixels(pixels, size * 4, 0);
        // La lupa por el centro del cristal; la mano, por la palma.
        var hotspot = kind == ImageCursor.ZoomIn ? 13 * size / Design : 16 * size / Design;
        return ToCursor(pixels, size, (int)Math.Round(hotspot));
    }

    // Cuatro dedos y el pulgar sobre la palma; cerrada, los dedos doblados (solo los nudillos asoman).
    private static Geometry Hand(bool open)
    {
        Geometry shape = new RectangleGeometry(new Rect(9, 13.5, 14.5, 13.5), 4.5, 4.5);
        double[] x = [9.4, 13.1, 16.8, 20.4];
        double[] top = open ? [7.5, 5, 5.8, 8.5] : [11.5, 11, 11.2, 12];
        for (var i = 0; i < 4; i++)
            shape = Union(shape, new RectangleGeometry(new Rect(x[i], top[i], 3.2, 18 - top[i]), 1.6, 1.6));
        var thumb = open
            ? new RectangleGeometry(new Rect(-1.6, -1.6, 9, 3.2), 1.6, 1.6,
                new TransformGroup { Children = { new RotateTransform(-140), new TranslateTransform(11, 21.5) } })
            : new RectangleGeometry(new Rect(-1.6, -1.6, 6.5, 3.2), 1.6, 1.6,
                new TransformGroup { Children = { new RotateTransform(-160), new TranslateTransform(12.5, 18.5) } });
        return Union(shape, thumb);
    }

    private static Geometry Union(Geometry a, Geometry b) => Geometry.Combine(a, b, GeometryCombineMode.Union, null);

    private static nint ToCursor(byte[] pixels, int size, int hotspot)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size, // de arriba abajo, como los píxeles de WPF
            biPlanes = 1,
            biBitCount = 32,
        };
        var screen = GetDC(0);
        var color = CreateDIBSection(screen, ref header, 0, out var bits, 0, 0);
        ReleaseDC(0, screen);
        if (color == 0)
            return 0;
        Marshal.Copy(pixels, 0, bits, pixels.Length);
        // Con alfa en el color, Windows no usa la máscara (pero tiene que estar).
        var mask = CreateBitmap(size, size, 1, 1, new byte[(size + 15) / 16 * 2 * size]);
        try
        {
            var info = new ICONINFO { fIcon = 0, xHotspot = hotspot, yHotspot = hotspot, hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            DeleteObject(mask);
            DeleteObject(color);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public int xHotspot, yHotspot;
        public nint hbmMask, hbmColor;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hwnd, nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER header, uint usage, out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte[] bits);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);

    [LibraryImport("user32.dll")]
    private static partial nint CreateIconIndirect(ref ICONINFO info);
}
