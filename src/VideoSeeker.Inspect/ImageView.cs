using System.Globalization;

namespace VideoSeeker.Inspect;

/// <summary>Un rectángulo con decimales (píxeles de la ventana, o fracciones 0..1 de la imagen).</summary>
public readonly record struct RectD(double X0, double Y0, double X1, double Y1)
{
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;
}

/// <summary>Lo que se le dice a mpv para ver la imagen así: <c>video-zoom</c> (log2) y <c>video-pan-x/y</c>.</summary>
public readonly record struct MpvView(float Zoom, float PanX, float PanY)
{
    public static readonly MpvView Fit = new(0, 0, 0);

    public string ZoomText => Zoom.ToString("R", CultureInfo.InvariantCulture);
    public string PanXText => PanX.ToString("R", CultureInfo.InvariantCulture);
    public string PanYText => PanY.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>Cómo se suaviza la imagen al ampliarla. Ajustada a la ventana, como siempre.</summary>
public enum ViewFilter
{
    /// <summary>Imagen entera: mpv con lo suyo (Lanczos) y el motor con bilineal, como antes de poder ampliar.</summary>
    Default,
    /// <summary>Ampliada: bicúbico (Catmull-Rom) en los dos, para que en pausa se vea igual que reproduciendo.</summary>
    Smooth,
    /// <summary>Muy ampliada: cada píxel del vídeo, un cuadrado nítido (vecino más cercano; el color, suavizado).</summary>
    Pixels,
}

/// <summary>
/// La imagen ampliada: cuánto (píxeles de pantalla por píxel del vídeo) y qué punto de la imagen queda en el centro de la
/// ventana. La pintan dos: mpv al reproducir (con <c>video-zoom</c> y <c>video-pan</c>) y el motor de inspección en pausa.
/// mpv recorta la imagen por píxeles enteros del vídeo (aspect.c, con enteros y floats de C): <see cref="Rects"/> repite
/// esas mismas cuentas para que, al pausar o reanudar, la imagen no se mueva ni un píxel. Mientras se arrastra o se anima
/// (<see cref="Smooth"/>), el motor usa el recorte con decimales, que va suave; al acabar se asienta en el de mpv.
/// Se usa desde el hilo de la interfaz (el motor la lee al pintar, también desde él).
/// </summary>
public sealed class ImageView
{
    /// <summary>Aumento máximo: 32 píxeles de pantalla por píxel del vídeo (o 8 veces la imagen entera, si es más).</summary>
    public const double MaxPixelScale = 32, MinFitMultiple = 8;
    /// <summary>Desde aquí (píxeles de pantalla por píxel del vídeo) los píxeles se ven nítidos.</summary>
    public const double PixelsFrom = 4;

    // El vídeo como lo ve mpv (video-params): w, h y su tamaño en pantalla (dw, dh; distintos si los píxeles no son cuadrados).
    private int _w, _h, _dw, _dh;

    /// <summary>Ya se sabe el tamaño del vídeo (hasta entonces, imagen entera).</summary>
    public bool Known => _w > 0 && _h > 0 && _dw > 0 && _dh > 0;
    public int VideoWidth => _w;
    public int VideoHeight => _h;
    public int DisplayWidth => _dw;
    public int DisplayHeight => _dh;

    /// <summary>Píxeles de pantalla por píxel del vídeo; 0 = la imagen entera, ajustada a la ventana (lo normal).</summary>
    public double Scale { get; private set; }
    /// <summary>Punto de la imagen (0..1) que queda en el centro de la ventana.</summary>
    public double CenterX { get; private set; } = 0.5;
    public double CenterY { get; private set; } = 0.5;
    /// <summary>Recorte con decimales para el motor (mientras se arrastra o se anima).</summary>
    public bool Smooth { get; set; }

    public bool IsFit => Scale <= 0;

    /// <summary>Cambia algo (para volver a pintar).</summary>
    public event Action? Changed;

    public void SetVideo(int width, int height, int displayWidth, int displayHeight)
    {
        if ((width, height, displayWidth, displayHeight) == (_w, _h, _dw, _dh))
            return;
        (_w, _h, _dw, _dh) = (width, height, displayWidth, displayHeight);
        Changed?.Invoke();
    }

    /// <summary>Otro vídeo: imagen entera y sin tamaño hasta que se sepa.</summary>
    public void Reset()
    {
        (_w, _h, _dw, _dh) = (0, 0, 0, 0);
        Scale = 0;
        CenterX = CenterY = 0.5;
        Smooth = false;
        Changed?.Invoke();
    }

    public void SetFit()
    {
        if (IsFit && CenterX == 0.5 && CenterY == 0.5)
            return;
        Scale = 0;
        CenterX = CenterY = 0.5;
        Changed?.Invoke();
    }

    /// <summary>Aumento de la imagen entera en esta ventana (el que pone mpv con video-zoom 0).</summary>
    public double FitScale(int windowW, int windowH) => Known ? BaseSize(windowW, windowH).W / (double)_dw : 1;

    /// <summary>Aumento con el que se ve ahora (el de la imagen entera si no está ampliada).</summary>
    public double EffectiveScale(int windowW, int windowH) => IsFit ? FitScale(windowW, windowH) : Scale;

    public double MaxScale(int windowW, int windowH) => Math.Max(MaxPixelScale, FitScale(windowW, windowH) * MinFitMultiple);

    /// <summary>Ampliada por encima de la imagen entera (se puede mover).</summary>
    public bool IsZoomedIn(int windowW, int windowH) => !IsFit && Scale > FitScale(windowW, windowH) * 1.0005;

    /// <summary>Ampliada y más grande que la ventana en algún sentido: se puede mover.</summary>
    public bool CanPan(int windowW, int windowH) => !IsFit && Known && (Scale * _dw > windowW + 0.5 || Scale * _dh > windowH + 0.5);

    public ViewFilter Filter => IsFit ? ViewFilter.Default : Scale >= PixelsFrom ? ViewFilter.Pixels : ViewFilter.Smooth;

    /// <summary>
    /// Pone el aumento y el centro (0..1). Un aumento igual o menor que el de la imagen entera (salvo "allowBelowFit", el
    /// tamaño real de un vídeo pequeño) vuelve a la imagen entera. El centro se ajusta para no dejar huecos.
    /// </summary>
    public void Set(double scale, double centerX, double centerY, int windowW, int windowH, bool allowBelowFit = false)
    {
        if (!Known || windowW <= 0 || windowH <= 0)
            return;
        var fit = FitScale(windowW, windowH);
        scale = Math.Min(scale, MaxScale(windowW, windowH));
        if (scale <= fit * 1.0005 && !(allowBelowFit && scale < fit * 0.9995))
        {
            SetFit();
            return;
        }
        Scale = scale;
        (CenterX, CenterY) = Clamp(scale, centerX, centerY, windowW, windowH);
        Changed?.Invoke();
    }

    /// <summary>
    /// Amplía (factor &gt; 1) o aleja dejando quieto el punto de la ventana (px, py). Alejando, se para en la imagen entera.
    /// </summary>
    public void ZoomAt(double factor, double px, double py, int windowW, int windowH)
    {
        if (!Known)
            return;
        var from = EffectiveScale(windowW, windowH);
        var (u, v) = ImagePoint(px, py, windowW, windowH);
        var to = from * factor;
        // Por debajo de la imagen entera solo se llega con el tamaño real (menú, Ctrl + 1); alejando se vuelve a ella.
        if (factor < 1 && to <= FitScale(windowW, windowH))
        {
            SetFit();
            return;
        }
        to = Math.Min(to, MaxScale(windowW, windowH));
        // El punto (u, v) sigue bajo (px, py).
        var (sw, sh) = (to * _dw, to * _dh);
        Set(to, u - (px - windowW / 2.0) / sw, v - (py - windowH / 2.0) / sh, windowW, windowH);
    }

    /// <summary>Mueve la imagen (dx, dy) píxeles de la ventana (hacia donde va el ratón).</summary>
    public void PanBy(double dx, double dy, int windowW, int windowH)
    {
        if (IsFit || !Known)
            return;
        Set(Scale, CenterX - dx / (Scale * _dw), CenterY - dy / (Scale * _dh), windowW, windowH, allowBelowFit: true);
    }

    /// <summary>Pone en el centro el punto (u, v) de la imagen (0..1), sin cambiar el aumento (el minimapa).</summary>
    public void CenterOn(double u, double v, int windowW, int windowH)
    {
        if (IsFit || !Known)
            return;
        Set(Scale, u, v, windowW, windowH, allowBelowFit: true);
    }

    /// <summary>
    /// Al cambiar el tamaño de la ventana se mantienen el aumento y el centro (se ve más o menos alrededor); si estaba
    /// ampliada y ahora la imagen entera ya es así de grande, vuelve a ajustarse.
    /// </summary>
    public void OnResize(int oldW, int oldH, int windowW, int windowH)
    {
        if (IsFit || !Known || windowW <= 0 || windowH <= 0)
            return;
        var zoomedBefore = oldW > 0 && oldH > 0 && Scale > FitScale(oldW, oldH) * 1.0005;
        if (zoomedBefore && Scale <= FitScale(windowW, windowH) * 1.0005)
            SetFit();
        else
            Set(Scale, CenterX, CenterY, windowW, windowH, allowBelowFit: true);
    }

    /// <summary>Copia la de otro vídeo (comparando): la misma zona (0..1) y el mismo aumento respecto a la imagen entera.</summary>
    public void CopyFrom(ImageView other, int otherW, int otherH, int windowW, int windowH)
    {
        if (!Known)
            return;
        if (other.IsFit || !other.Known)
        {
            SetFit();
            return;
        }
        var relative = other.Scale / other.FitScale(otherW, otherH);
        Smooth = other.Smooth;
        Set(relative * FitScale(windowW, windowH), other.CenterX, other.CenterY, windowW, windowH, allowBelowFit: true);
    }

    /// <summary>El punto de la imagen (0..1, puede salirse) que hay en (px, py) de la ventana.</summary>
    public (double U, double V) ImagePoint(double px, double py, int windowW, int windowH)
    {
        var s = EffectiveScale(windowW, windowH);
        var (cx, cy) = IsFit ? (0.5, 0.5) : (CenterX, CenterY);
        return (cx + (px - windowW / 2.0) / (s * _dw), cy + (py - windowH / 2.0) / (s * _dh));
    }

    /// <summary>Lo que se ve de la imagen (0..1), para el recuadro del minimapa.</summary>
    public RectD VisibleArea(int windowW, int windowH)
    {
        if (IsFit || !Known)
            return new RectD(0, 0, 1, 1);
        var hw = windowW / (2.0 * Scale * _dw);
        var hh = windowH / (2.0 * Scale * _dh);
        return new RectD(Math.Max(0, CenterX - hw), Math.Max(0, CenterY - hh), Math.Min(1, CenterX + hw), Math.Min(1, CenterY + hh));
    }

    private (double X, double Y) Clamp(double scale, double cx, double cy, int windowW, int windowH)
    {
        double Axis(double c, double size, double window)
        {
            var half = window / (2 * size);
            return size <= window ? 0.5 : Math.Clamp(c, half, 1 - half);
        }
        return (Axis(cx, scale * _dw, windowW), Axis(cy, scale * _dh, windowH));
    }

    // ---- Lo que hace mpv (video/out/aspect.c), con sus tipos: int, int64 y float de C ----

    // aspect_calc_panscan sin panscan ni unscaled, con píxeles de pantalla cuadrados: el tamaño de la imagen entera.
    private (int W, int H) BaseSize(int windowW, int windowH)
    {
        var fwidth = windowW;
        var fheight = (int)(double)((float)windowW / _dw * _dh);
        if (fheight > windowH || fheight < _h)
        {
            var tmpw = (int)(double)((float)windowH / _dh * _dw);
            if (tmpw <= windowW)
            {
                fheight = windowH;
                fwidth = tmpw;
            }
        }
        return (fwidth, fheight);
    }

    /// <summary>
    /// Lo que hay que decirle a mpv. Se eligen zoom y pan para que sus cuentas (con truncados) caigan en el medio de los
    /// enteros que queremos, lejos de los bordes donde un redondeo distinto cambiaría el resultado. El borde izquierdo y el
    /// de arriba se colocan para que el recorte de mpv empiece justo en el píxel del vídeo que tocaba.
    /// </summary>
    public MpvView ForMpv(int windowW, int windowH)
    {
        if (IsFit || !Known || windowW <= 0 || windowH <= 0)
            return MpvView.Fit;
        var (bw, bh) = BaseSize(windowW, windowH);
        // Ancho escalado en entero: el que queremos más medio píxel, para que el truncado de mpv dé justo ese.
        var wantW = Math.Max(1, (long)Math.Round(Scale * _dw));
        var zoom = (float)Math.Log2((wantW + 0.5) / bw);
        var sw = Scaled(bw, zoom);
        var sh = Scaled(bh, zoom);
        return new MpvView(zoom, PanFor(sw, windowW, CenterX, _w), PanFor(sh, windowH, CenterY, _h));
    }

    private static long Scaled(int baseSize, float zoom) => Math.Max(1, (long)((float)baseSize * (MathF.Pow(2, zoom) * 1f)));

    // El pan que pone el borde de la imagen en el entero elegido: el que deja el primer píxel visible del vídeo entero.
    private static float PanFor(long scaled, int window, double center, int srcSize)
    {
        if (scaled <= window)
            return 0;
        var start = window / 2.0 - center * scaled; // dónde empieza la imagen, con decimales (negativo: sale por la izquierda)
        var srcStart = -start * srcSize / scaled;    // primer píxel del vídeo que se ve, con decimales
        var k = Math.Round(srcStart);
        long d = k > 0 ? (long)Math.Floor(-k * scaled / srcSize) : (long)Math.Round(start);
        d = Math.Clamp(d, window - scaled, 0);
        // trunc de mpv: con negativos va hacia el cero, así que se apunta medio píxel más allá.
        var target = d < 0 ? d - 0.5 : d + 0.5;
        return (float)((target - (window - scaled) * 0.5) / scaled);
    }

    /// <summary>
    /// Qué parte de la ventana ocupa la imagen y qué parte del vídeo (0..1) se ve en ella. Sin ampliar, igual que mpv sin
    /// zoom; ampliada, el recorte entero de mpv o, con <see cref="Smooth"/>, el exacto con decimales. Null si aún no se sabe
    /// el tamaño del vídeo.
    /// </summary>
    public (RectD Dst, RectD Src)? Rects(int windowW, int windowH)
    {
        if (!Known || windowW <= 0 || windowH <= 0)
            return null;
        if (Smooth && !IsFit)
            return SmoothRects(windowW, windowH);
        var (bw, bh) = BaseSize(windowW, windowH);
        var view = ForMpv(windowW, windowH);
        var (dx0, dx1, sx0, sx1) = Split(_w, windowW, Scaled(bw, view.Zoom), view.PanX);
        var (dy0, dy1, sy0, sy1) = Split(_h, windowH, Scaled(bh, view.Zoom), view.PanY);
        return (new RectD(dx0, dy0, dx1, dy1), new RectD(sx0 / (double)_w, sy0 / (double)_h, sx1 / (double)_w, sy1 / (double)_h));
    }

    /// <summary>
    /// Los márgenes que mpv dará en osd-dimensions (ml, mt, mr, mb): de los bordes de la ventana a los de la imagen
    /// escalada antes de recortarla (negativos si se sale). Para comprobar que estas cuentas son las suyas.
    /// </summary>
    public (int Left, int Top, int Right, int Bottom)? MpvMargins(int windowW, int windowH)
    {
        if (!Known || windowW <= 0 || windowH <= 0)
            return null;
        var (bw, bh) = BaseSize(windowW, windowH);
        var view = ForMpv(windowW, windowH);
        var (l, r) = Margins(windowW, Scaled(bw, view.Zoom), view.PanX);
        var (t, b) = Margins(windowH, Scaled(bh, view.Zoom), view.PanY);
        return (l, t, r, b);

        static (int, int) Margins(int dstSize, long scaled, float pan)
        {
            var start = (int)((float)(dstSize - scaled) * 0.5f + pan * scaled);
            return (start, dstSize - (int)(start + scaled));
        }
    }

    // src_dst_split_scaling con align 0 (centrado), sin video-scale ni recenter.
    private static (int D0, int D1, int S0, int S1) Split(int srcSize, int dstSize, long scaled, float pan)
    {
        const float align = 0.5f;
        var dstStart = (int)((float)(dstSize - scaled) * align + pan * scaled);
        var dstEnd = (int)(dstStart + scaled);
        long srcStart = 0, srcEnd = srcSize;
        long sSrc = srcEnd - srcStart, sDst = (long)dstEnd - dstStart;
        if (dstStart < 0)
        {
            var border = (int)(-(long)dstStart * sSrc / sDst);
            srcStart += border;
            dstStart = 0;
        }
        if (dstEnd > dstSize)
        {
            var border = (int)(((long)dstEnd - dstSize) * sSrc / sDst);
            srcEnd -= border;
            dstEnd = dstSize;
        }
        var (s0, s1) = ClampSize(srcSize, (int)srcStart, (int)srcEnd);
        var (d0, d1) = ClampSize(dstSize, dstStart, dstEnd);
        return (d0, d1, s0, s1);
    }

    private static (int, int) ClampSize(int size, int start, int end)
    {
        start = Math.Max(0, start);
        end = Math.Min(size, end);
        return start >= end ? (0, 1) : (start, end);
    }

    private (RectD, RectD) SmoothRects(int windowW, int windowH)
    {
        var (sw, sh) = (Scale * _dw, Scale * _dh);
        var x0 = windowW / 2.0 - CenterX * sw;
        var y0 = windowH / 2.0 - CenterY * sh;
        var dst = new RectD(Math.Max(0, x0), Math.Max(0, y0), Math.Min(windowW, x0 + sw), Math.Min(windowH, y0 + sh));
        var src = new RectD((dst.X0 - x0) / sw, (dst.Y0 - y0) / sh, (dst.X1 - x0) / sw, (dst.Y1 - y0) / sh);
        return (dst, src);
    }
}
