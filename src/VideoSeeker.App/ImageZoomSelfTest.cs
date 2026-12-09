using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VideoSeeker.Inspect;

namespace VideoSeeker.App;

/// <summary>
/// Prueba automática de la imagen ampliada (VIDEOSEEKER_SELFTEST=ampliar): ampliando, el punto bajo el cursor no se
/// mueve; la vista se para en los bordes de la imagen; las cuentas del recorte son las de mpv (sus márgenes en
/// osd-dimensions, con varios tamaños de ventana y aumentos); en pausa, la imagen del motor y la de mpv coinciden al píxel
/// (al pausar o reanudar no se mueve); Ctrl + rueda que viene de las barras no amplía; el botón y su menú; comparando,
/// las dos imágenes van juntas; y al abrir otro vídeo vuelve a la imagen entera. Escribe selftest.log y cierra.
/// </summary>
public partial class MainWindow
{
    public static bool ImageZoomSelfTestEnabled => Environment.GetEnvironmentVariable("VIDEOSEEKER_SELFTEST") == "ampliar";

    private async Task RunImageZoomSelfTest()
    {
        var lines = new List<string>();
        var failures = 0;
        void Log(string text) => lines.Add($"{DateTime.Now:HH:mm:ss.fff} {text}");
        void Check(bool ok, string what)
        {
            Log((ok ? "OK    " : "FALLO ") + what);
            if (!ok)
                failures++;
        }
        var folder = Path.Combine(_store.Folder, "resultados", "ampliar");
        Directory.CreateDirectory(folder);
        try
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while ((_duration <= 0 || !_imageA.View.Known || _engine == null) && wait.ElapsedMilliseconds < 15000)
                await Task.Delay(100);
            await Task.Delay(800);
            _zoomInstant = true;
            var a = _imageA;
            var view = a.View;
            Check(view.Known, $"tamaño del vídeo: {view.VideoWidth}×{view.VideoHeight} (en pantalla {view.DisplayWidth}×{view.DisplayHeight})");
            Log($"imagen {a.W}×{a.H}, entera al {a.View.FitScale(a.W, a.H) * 100:0.#} %");

            // ---- 1. Cuentas sin mpv ----
            var probe = new ImageView();
            probe.SetVideo(view.VideoWidth, view.VideoHeight, view.DisplayWidth, view.DisplayHeight);
            (int W, int H)[] sizes = [(a.W, a.H), (1280, 720), (1111, 777), (1919, 1001), (800, 1200)];
            var fixedOk = true;
            var bordersOk = true;
            var rectsOk = true;
            var worst = 0.0;
            foreach (var (w, h) in sizes)
            {
                probe.SetFit();
                probe.ZoomAt(3, w * 0.3, h * 0.6, w, h);
                var before = probe.ImagePoint(w * 0.4, h * 0.45, w, h);
                probe.ZoomAt(1.7, w * 0.4, h * 0.45, w, h);
                var after = probe.ImagePoint(w * 0.4, h * 0.45, w, h);
                if (Math.Abs(before.U - after.U) > 1e-9 || Math.Abs(before.V - after.V) > 1e-9)
                {
                    fixedOk = false;
                    Log($"      {w}×{h}: el punto bajo el cursor pasa de {before.U:0.0000},{before.V:0.0000} a {after.U:0.0000},{after.V:0.0000}");
                }
                probe.PanBy(1e7, 1e7, w, h);
                var topLeft = probe.VisibleArea(w, h);
                probe.PanBy(-1e8, -1e8, w, h);
                var bottomRight = probe.VisibleArea(w, h);
                if (topLeft.X0 != 0 || topLeft.Y0 != 0 || Math.Abs(bottomRight.X1 - 1) > 1e-12 || Math.Abs(bottomRight.Y1 - 1) > 1e-12)
                {
                    bordersOk = false;
                    Log($"      {w}×{h}: arriba a la izquierda {topLeft}, abajo a la derecha {bottomRight}");
                }
                // El recorte entero (el de mpv) y el exacto difieren poco: mpv deja el borde izquierdo / de arriba en un
                // píxel entero del vídeo (hasta medio píxel del exacto) y trunca el del otro lado (menos de uno más), y sus
                // tamaños son enteros (la imagen entera truncada, la ampliada también): hasta 2 píxeles de la ventana más,
                // que alejada son varios del vídeo.
                foreach (var scale in new[] { 1.01, 1.5, 2.37, 4, 7.3, 16, 31.9 })
                    foreach (var (cx, cy) in new[] { (0.5, 0.5), (0.123, 0.877), (0.61, 0.29), (0.999, 0.001) })
                    {
                        var fit = probe.FitScale(w, h);
                        probe.Set(fit * scale, cx, cy, w, h);
                        probe.Smooth = false;
                        var whole = probe.Rects(w, h)!.Value;
                        probe.Smooth = true;
                        var exact = probe.Rects(w, h)!.Value;
                        probe.Smooth = false;
                        var dx = Math.Max(Math.Abs(whole.Src.X0 - exact.Src.X0) * view.VideoWidth, Math.Abs(whole.Src.X1 - exact.Src.X1) * view.VideoWidth);
                        var dy = Math.Max(Math.Abs(whole.Src.Y0 - exact.Src.Y0) * view.VideoHeight, Math.Abs(whole.Src.Y1 - exact.Src.Y1) * view.VideoHeight);
                        // Píxeles del vídeo por píxel de la ventana, en cada sentido.
                        var perX = exact.Src.Width * view.VideoWidth / exact.Dst.Width;
                        var perY = exact.Src.Height * view.VideoHeight / exact.Dst.Height;
                        var (tolX, tolY) = (1.5 + 2 * perX, 1.5 + 2 * perY);
                        worst = Math.Max(worst, Math.Max(dx / tolX, dy / tolY));
                        if (dx > tolX || dy > tolY || whole.Dst.X0 < 0 || whole.Dst.Y0 < 0 || whole.Dst.X1 > w || whole.Dst.Y1 > h)
                        {
                            rectsOk = false;
                            Log($"      {w}×{h} ×{scale} en {cx},{cy}: entero {whole.Dst}/{whole.Src}, exacto {exact.Dst}/{exact.Src}");
                        }
                    }
            }
            Check(fixedOk, "al ampliar, el punto bajo el cursor no se mueve");
            Check(bordersOk, "la vista se para en los bordes de la imagen");
            Check(rectsOk, $"el recorte de mpv y el exacto difieren en menos de 1,5 píxeles del vídeo más 2 de la ventana (como mucho, {worst:0.##} de eso)");

            // ---- 2. Ctrl + rueda ----
            ImageFit();
            var fitA = view.FitScale(a.W, a.H);
            _lastWheelElsewhere = Environment.TickCount64;
            OnZoomWheel(a, 120, ctrl: true, a.W / 2.0, a.H / 2.0);
            Check(view.IsFit, "Ctrl + rueda justo después de girarla en las barras no amplía");
            _lastWheelElsewhere = Environment.TickCount64 - 5000;
            OnZoomWheel(a, 120, ctrl: false, a.W / 2.0, a.H / 2.0);
            Check(view.IsFit, "la rueda sin Ctrl no amplía");
            OnZoomWheel(a, 120, ctrl: true, a.W * 0.3, a.H * 0.3);
            Check(!view.IsFit && Math.Abs(view.Scale / fitA - ZoomNotch) < 1e-6, $"una muesca de Ctrl + rueda: ×{view.Scale / fitA:0.####}");
            OnZoomWheel(a, -120, ctrl: true, a.W * 0.3, a.H * 0.3);
            Check(view.IsFit, "una muesca hacia atrás vuelve a la imagen entera");
            OnZoomWheel(a, -120, ctrl: true, a.W * 0.3, a.H * 0.3);
            Check(view.IsFit && a.Sent == MpvView.Fit, "alejando más se queda en la imagen entera");

            // ---- 3. El botón y su menú ----
            ImageZoomPreset(4);
            Check(ImageZoomText.Visibility == Visibility.Visible && ImageZoomText.Text == S.ZoomPercent(400) && ImageZoomGlyph.Visibility != Visibility.Visible,
                $"botón al 400 %: «{ImageZoomText.Text}»");
            var menu = ShowImageZoomMenu();
            var checkedItems = menu.Items.OfType<System.Windows.Controls.MenuItem>().Where(i => i.IsChecked).Select(i => i.Header).ToList();
            menu.IsOpen = false;
            Check(checkedItems.Count == 1 && Equals(checkedItems[0], S.ZoomPercent(400)), $"en el menú, marcado: {string.Join(", ", checkedItems)}");
            Check(view.Filter == ViewFilter.Pixels, "al 400 %, píxeles nítidos");
            ImageFit();
            Check(ImageZoomGlyph.Visibility == Visibility.Visible && ImageZoomButton.Background == Brushes.Transparent, "imagen entera: la lupa, sin color");

            // ---- 4. Los márgenes de mpv, con varios tamaños de ventana ----
            var state = WindowState;
            var marginsOk = true;
            var tried = 0;
            foreach (var size in new[] { (0.0, 0.0), (1111.0, 777.0), (1503.0, 911.0) })
            {
                if (size.Item1 > 0)
                {
                    WindowState = WindowState.Normal;
                    Width = size.Item1;
                    Height = size.Item2;
                    await Task.Delay(700);
                }
                var fit = view.FitScale(a.W, a.H);
                foreach (var scale in new[] { 1.37, 3, 7.77, 1 / fit, 2.5 / fit, 20 })
                    foreach (var (cx, cy) in new[] { (0.5, 0.5), (0.31, 0.72), (0.02, 0.97) })
                    {
                        view.Set(scale * fit, cx, cy, a.W, a.H, allowBelowFit: true);
                        a.Apply();
                        await Task.Delay(120);
                        tried++;
                        var expected = view.MpvMargins(a.W, a.H);
                        var got = (L: _player.GetNumber("osd-dimensions/ml"), T: _player.GetNumber("osd-dimensions/mt"),
                            R: _player.GetNumber("osd-dimensions/mr"), B: _player.GetNumber("osd-dimensions/mb"),
                            W: _player.GetNumber("osd-dimensions/w"), H: _player.GetNumber("osd-dimensions/h"));
                        if (expected is not { } e || got.L != e.Left || got.T != e.Top || got.R != e.Right || got.B != e.Bottom
                            || got.W != a.W || got.H != a.H)
                        {
                            marginsOk = false;
                            Log($"      {a.W}×{a.H} ×{scale:0.###} en {cx},{cy}: mpv {got}, calculado {expected}");
                        }
                    }
                Log($"      ventana {a.W}×{a.H}: probado");
            }
            WindowState = state;
            await Task.Delay(700);
            Check(marginsOk, $"el recorte calculado es el de mpv ({tried} casos)");

            // ---- 5. En pausa, el motor y mpv al píxel ----
            _nav.Pause();
            _nav.SeekTo(Zoom.Grid.TimeOf(Zoom.Grid.FrameAt(_duration * 0.3)));
            await Task.Delay(1200);
            foreach (var (name, scale, px, py) in new[] { ("x2,5", 2.5, 0.37, 0.41), ("x8", 8.0, 0.62, 0.55), ("real", 1.0, 0.5, 0.5) })
            {
                var fit = view.FitScale(a.W, a.H);
                view.SetFit();
                ZoomImageTo(a, Math.Max(scale, fit * 1.2), toFit: false, a.W * px, a.H * py);
                HideMinimap();
                // Que el motor vuelva a pintarse encima (lo pide el siguiente paso de la navegación).
                _nav.SeekTo(_nav.CurrentTime);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!_engine!.Showing && clock.ElapsedMilliseconds < 3000)
                    await Task.Delay(50);
                await Task.Delay(700);
                if (!_engine.Showing)
                {
                    Log($"      {name}: el motor no enseña el frame (sin caché): no se compara");
                    continue;
                }
                var engineShot = CaptureArea(VideoArea, Path.Combine(folder, $"{name}-motor.png"));
                _engine.Hide();
                await Task.Delay(500);
                var mpvShot = CaptureArea(VideoArea, Path.Combine(folder, $"{name}-mpv.png"));
                if (engineShot == null || mpvShot == null)
                {
                    Check(false, $"{name}: captura de la imagen");
                    continue;
                }
                var (bestX, bestY, best, atZero) = BestShift(engineShot.Value, mpvShot.Value);
                Check(bestX == 0 && bestY == 0 && atZero < 12,
                    $"{name} ({view.Scale * 100:0} %, {view.Filter}): motor y mpv coinciden (desplazamiento {bestX},{bestY}; diferencia media {atZero:0.0}, la menor {best:0.0})");
            }
            _nav.SeekTo(_nav.CurrentTime);

            // ---- 6. Comparando: las dos van juntas ----
            ImageFit();
            OpenCompare(_currentPath!, _nav.CurrentTime);
            var compareClock = System.Diagnostics.Stopwatch.StartNew();
            while ((_compare is not { Ready: true } || _imageB?.View.Known != true) && compareClock.ElapsedMilliseconds < 15000)
                await Task.Delay(100);
            if (_imageB is { } b && b.View.Known)
            {
                await Task.Delay(500);
                ZoomImageTo(a, view.FitScale(a.W, a.H) * 3, toFit: false, a.W * 0.7, a.H * 0.3);
                var relA = view.Scale / view.FitScale(a.W, a.H);
                var relB = b.View.Scale / b.View.FitScale(b.W, b.H);
                Check(Math.Abs(relA - relB) < 1e-6 && Math.Abs(view.CenterX - b.View.CenterX) < 0.02 && Math.Abs(view.CenterY - b.View.CenterY) < 0.02
                    && b.Sent != MpvView.Fit,
                    $"B se amplía con A: ×{relA:0.###} / ×{relB:0.###}, centro {view.CenterX:0.###},{view.CenterY:0.###} / {b.View.CenterX:0.###},{b.View.CenterY:0.###}");
                ZoomImageWheel(b, 120, b.W / 2.0, b.H / 2.0);
                Check(Math.Abs(view.Scale / view.FitScale(a.W, a.H) - 3 * ZoomNotch) < 1e-3, $"Ctrl + rueda sobre B amplía también A (×{view.Scale / view.FitScale(a.W, a.H):0.###})");
                CloseCompare();
                await Task.Delay(600);
                Check(_imageB == null && !view.IsFit, "al cerrar la comparación, A sigue ampliada");
            }
            else
            {
                Check(false, "comparar: B no llega a abrirse");
            }

            // ---- 7. Otro vídeo: imagen entera ----
            ImageZoomPreset(2);
            var path = _currentPath!;
            Open(path);
            Check(view.IsFit && _player.GetNumber("video-zoom") == 0, $"al abrir otro vídeo, la imagen entera (video-zoom {_player.GetNumber("video-zoom")})");
            var reopen = System.Diagnostics.Stopwatch.StartNew();
            while (!view.Known && reopen.ElapsedMilliseconds < 8000)
                await Task.Delay(100);
            Check(view.Known, "y vuelve a saber su tamaño");
        }
        catch (Exception e)
        {
            Check(false, $"excepción: {e}");
        }
        finally
        {
            _zoomInstant = false;
            Log(failures == 0 ? "TODO OK" : $"{failures} FALLOS");
            File.WriteAllLines(Path.Combine(_store.Folder, "selftest.log"), lines);
            Close();
        }
    }

    // Lo que se ve en pantalla en el hueco de la imagen, en BGRA (y guardado en "path").
    private (byte[] Pixels, int Width, int Height)? CaptureArea(FrameworkElement area, string path)
    {
        var origin = area.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(area);
        var (x, y) = ((int)Math.Round(origin.X), (int)Math.Round(origin.Y));
        var (w, h) = ((int)Math.Round(area.ActualWidth * dpi.DpiScaleX), (int)Math.Round(area.ActualHeight * dpi.DpiScaleY));
        if (w <= 0 || h <= 0)
            return null;
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, w, h, screen, x, y, 0x00CC0020 | 0x40000000 /* SRCCOPY | CAPTUREBLT */);
            SelectObject(memory, old);
            var source = new FormatConvertedBitmap(Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()),
                PixelFormats.Bgra32, null, 0);
            var pixels = new byte[w * h * 4];
            source.CopyPixels(pixels, w * 4, 0);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var stream = File.Create(path))
                encoder.Save(stream);
            return (pixels, w, h);
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    // El desplazamiento (−3..3 píxeles) con el que las dos capturas se parecen más, y la diferencia media de brillo (0..255).
    private static (int X, int Y, double Best, double AtZero) BestShift((byte[] Pixels, int Width, int Height) one, (byte[] Pixels, int Width, int Height) two)
    {
        var (w, h) = (Math.Min(one.Width, two.Width), Math.Min(one.Height, two.Height));
        static double Luma(byte[] p, int stride, int x, int y)
        {
            var i = y * stride + x * 4;
            return 0.114 * p[i] + 0.587 * p[i + 1] + 0.299 * p[i + 2];
        }
        var best = (X: 0, Y: 0, Diff: double.MaxValue);
        var atZero = 0.0;
        const int margin = 8, step = 3;
        for (var dy = -3; dy <= 3; dy++)
            for (var dx = -3; dx <= 3; dx++)
            {
                double sum = 0;
                long n = 0;
                for (var y = margin; y < h - margin; y += step)
                    for (var x = margin; x < w - margin; x += step)
                    {
                        sum += Math.Abs(Luma(one.Pixels, one.Width * 4, x, y) - Luma(two.Pixels, two.Width * 4, x + dx, y + dy));
                        n++;
                    }
                var diff = n > 0 ? sum / n : 0;
                if (dx == 0 && dy == 0)
                    atZero = diff;
                if (diff < best.Diff)
                    best = (dx, dy, diff);
            }
        return (best.X, best.Y, best.Diff, atZero);
    }
}
