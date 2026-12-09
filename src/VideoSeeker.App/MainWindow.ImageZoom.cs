using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VideoSeeker.App.Controls;
using VideoSeeker.Inspect;
using VideoSeeker.Playback;

namespace VideoSeeker.App;

/// <summary>
/// Una imagen que se puede ampliar: la vista (<see cref="ImageView"/>) y quién la pinta (mpv y el motor de inspección).
/// La del vídeo abierto y, comparando, la del segundo.
/// </summary>
internal sealed class ZoomedImage(VideoSurface surface, MpvPlayer player, Func<InspectionEngine?> engine, FrameworkElement area)
{
    public ImageView View { get; } = new();
    public VideoSurface Surface { get; } = surface;
    public MpvPlayer Player { get; } = player;
    public InspectionEngine? Engine => engine();
    /// <summary>El hueco de la imagen en la ventana (para colocar el minimapa y el rótulo).</summary>
    public FrameworkElement Area { get; } = area;
    // Lo último que se le dijo a mpv: solo se le manda lo que cambia.
    private MpvView _sent = MpvView.Fit;
    private int _sentScaler;
    private (int W, int H) _size;

    public int W => Surface.Placement.W;
    public int H => Surface.Placement.H;
    public bool CanPan => View.CanPan(W, H);
    public double EffectiveScale => View.EffectiveScale(W, H);

    /// <summary>Lee de mpv el tamaño del vídeo (tras su primer frame). False si aún no lo sabe.</summary>
    public bool ReadVideoSize()
    {
        try
        {
            if (Player.VideoSize() is not { } size)
                return false;
            View.SetVideo(size.W, size.H, size.DisplayW, size.DisplayH);
            return true;
        }
        catch (Exception e) when (e is MpvException or NullReferenceException)
        {
            return false;
        }
    }

    /// <summary>Pinta la vista: se la dice a mpv (si cambió) y vuelve a pintar el frame del motor, si es el que se ve.</summary>
    public void Apply()
    {
        var (w, h) = (W, H);
        var mpv = View.ForMpv(w, h);
        var scaler = View.Filter switch { ViewFilter.Smooth => 1, ViewFilter.Pixels => 2, _ => 0 };
        try
        {
            if (mpv != _sent)
            {
                Player.SetZoom(mpv.ZoomText, mpv.PanXText, mpv.PanYText);
                _sent = mpv;
            }
            if (scaler != _sentScaler)
            {
                Player.SetScalerMode(scaler);
                _sentScaler = scaler;
            }
        }
        catch (Exception e) when (e is MpvException or NullReferenceException)
        {
            // mpv aún no ha arrancado o se está cerrando: lo verá en el siguiente cambio.
        }
        if (Engine is { } inspect)
        {
            inspect.View = View;
            inspect.Refresh();
        }
    }

    /// <summary>La imagen cambió de tamaño: se mantienen el aumento y el centro (o vuelve a la imagen entera).</summary>
    public void OnResized()
    {
        var size = (W, H);
        if (size.W <= 0 || size.H <= 0)
            return;
        View.OnResize(_size.W, _size.H, size.W, size.H);
        _size = size;
    }

    /// <summary>Lo que mpv tiene puesto ahora (para las autopruebas).</summary>
    public MpvView Sent => _sent;
}

/// <summary>
/// Ampliar la imagen del vídeo y moverse por ella (Mario, 8 de diciembre). Ctrl + rueda sobre la imagen amplía alrededor
/// del cursor (×1,26 por muesca, como Ctrl + rueda en las barras) y alejando se para en la imagen entera; también la rueda
/// con el botón central pulsado. Ctrl + arrastrar o arrastrar con el botón central la mueven; Ctrl + 0, imagen entera; Ctrl + 1, tamaño real (un píxel del vídeo por
/// píxel de la pantalla); Ctrl + «+» / «−», ampliar o alejar desde el centro. Con Ctrl pulsado el cursor es una lupa (o
/// una mano, ampliada) y, si se mantiene, un rótulo junto a él dice qué hacen la rueda y el arrastre. El botón de abajo
/// enseña el aumento (en ámbar, como la velocidad cambiada) y abre los tamaños habituales; el minimapa, arriba a la
/// derecha, enseña qué parte se ve. La vista sigue al pausar, reanudar y saltar; al abrir otro vídeo vuelve a la imagen
/// entera. Comparando, las dos imágenes van juntas: la misma zona y el mismo aumento respecto a su imagen entera.
/// </summary>
public partial class MainWindow
{
    private const double ZoomNotch = 1.2599210498948732; // 2^(1/3): tres muescas, el doble
    private const double ZoomAnimationMs = 130;
    private const int ZoomHintDelayMs = 600, MinimapShowMs = 1500;
    private static readonly double[] ZoomPresets = [2, 4, 8, 16];

    private ZoomedImage _imageA = null!;
    private ZoomedImage? _imageB;
    private ComparePane? _imageBPane;

    // La animación de un cambio de aumento (rueda, teclas, menú): de un aumento a otro dejando quieto un punto.
    private sealed class ZoomAnimation
    {
        public required ZoomedImage Image;
        public double From, To;
        public bool ToFit;
        public double U, V, Px, Py;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
    }

    private ZoomAnimation? _zoomAnimation;
    // Sin animación (las autopruebas: cada paso se comprueba al momento).
    private bool _zoomInstant;
    private readonly DispatcherTimer _zoomHintTimer = new() { Interval = TimeSpan.FromMilliseconds(ZoomHintDelayMs) };
    private readonly DispatcherTimer _zoomHintFollow = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _minimapTimer = new() { Interval = TimeSpan.FromMilliseconds(MinimapShowMs) };
    private ZoomedImage? _minimapImage;
    private (ZoomedImage Image, double Time)? _minimapThumb;
    private bool _minimapDragging;

    /// <summary>Se llama al crear la ventana, con la imagen del vídeo abierto ya creada.</summary>
    private void InitImageZoom()
    {
        HookZoomSurface(_imageA);
        _player.FirstFrame += () => Dispatcher.BeginInvoke(() => OnZoomVideoReady(_imageA));
        _player.Restarted += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_imageA.View.Known && _duration > 0)
                OnZoomVideoReady(_imageA);
        });

        PreviewKeyDown += OnZoomPreviewKeyDown;
        PreviewKeyUp += OnZoomPreviewKeyUp;
        Deactivated += (_, _) => HideZoomHint();
        _zoomHintTimer.Tick += (_, _) => ShowZoomHint();
        _zoomHintFollow.Tick += (_, _) => FollowZoomHint();
        _minimapTimer.Tick += (_, _) => OnMinimapTimer();
        MinimapPopup.Opened += (_, _) => NotTopmost(MinimapPopup);
        ZoomHintPopup.Opened += (_, _) => NotTopmost(ZoomHintPopup);
        MinimapBox.MouseLeftButtonDown += OnMinimapMouseDown;
        MinimapBox.MouseMove += OnMinimapMouseMove;
        MinimapBox.MouseLeftButtonUp += OnMinimapMouseUp;
        MinimapBox.LostMouseCapture += (_, _) => EndMinimapDrag();
        MinimapBox.MouseLeave += (_, _) => _minimapTimer.Start();
        ImageZoomButton.MouseEnter += (_, _) =>
        {
            if (!_imageA.View.IsFit)
                ShowMinimap(_imageA);
        };
        ImageZoomButton.MouseLeave += (_, _) => _minimapTimer.Start();
        UpdateImageZoomUi();
    }

    private void HookZoomSurface(ZoomedImage image)
    {
        var surface = image.Surface;
        surface.HasImage = () => image.View.Known;
        surface.CanPan = () => image.CanPan;
        surface.Wheel += delta => OnZoomWheel(image, delta);
        // Con el central pulsado, la rueda amplía sin Ctrl (y sin la espera de la rueda que viene de las barras: el botón
        // ya está pulsado sobre la imagen).
        surface.MiddleWheel += delta =>
        {
            if (surface.CursorPoint() is { } p)
                ZoomImageWheel(image, delta, p.X, p.Y);
        };
        surface.PanStarted += () =>
        {
            StopZoomAnimation();
            HideZoomHint();
            image.View.Smooth = true;
            ShowMinimap(image);
        };
        surface.PanMoved += (dx, dy) =>
        {
            image.View.PanBy(dx, dy, image.W, image.H);
            ApplyLinked(image);
            ShowMinimap(image);
        };
        surface.PanEnded += () =>
        {
            image.View.Smooth = false;
            ApplyLinked(image);
        };
    }

    /// <summary>El segundo vídeo al comparar: su imagen va con la del primero.</summary>
    private void AttachImageZoomB(ComparePane pane)
    {
        var image = new ZoomedImage(pane.Surface, pane.Player, () => pane.Engine, pane.Placeholder);
        _imageB = image;
        _imageBPane = pane;
        HookZoomSurface(image);
        pane.Surface.Resized += () =>
        {
            if (_imageB == image)
                OnZoomResized(image);
        };
        pane.Player.FirstFrame += () => Dispatcher.BeginInvoke(() =>
        {
            if (_imageB == image)
                OnZoomVideoReady(image);
        });
    }

    /// <summary>El segundo vídeo cambia de archivo (o se cierra): imagen entera hasta saber su tamaño.</summary>
    private void ResetImageZoomB()
    {
        if (_imageB == null)
            return;
        if (_compare == null || _imageBPane != _compare)
        {
            if (_minimapImage == _imageB)
                HideMinimap();
            if (_zoomAnimation?.Image == _imageB)
                StopZoomAnimation();
            _imageB = null;
            _imageBPane = null;
            return;
        }
        _imageB.View.Reset();
        _imageB.Apply();
    }

    private ZoomedImage? OtherImage(ZoomedImage image) =>
        image == _imageA ? (_imageB != null && _imageBPane == _compare ? _imageB : null) : _imageA;

    /// <summary>Otro vídeo en A: imagen entera (y B con él).</summary>
    private void ResetImageZoom()
    {
        StopZoomAnimation();
        HideMinimap();
        HideZoomHint();
        _imageA.View.Reset();
        _imageA.Apply();
        if (OtherImage(_imageA) is { } b)
        {
            b.View.SetFit();
            b.Apply();
        }
        UpdateImageZoomUi();
    }

    private void OnZoomVideoReady(ZoomedImage image)
    {
        image.ReadVideoSize();
        if (image != _imageA && _imageA.View.Known)
            image.View.CopyFrom(_imageA.View, _imageA.W, _imageA.H, image.W, image.H);
        image.Apply();
        if (image == _imageA)
            UpdateImageZoomUi();
    }

    private void OnZoomResized(ZoomedImage image)
    {
        image.OnResized();
        if (image != _imageA && _imageA.View.Known)
            image.View.CopyFrom(_imageA.View, _imageA.W, _imageA.H, image.W, image.H);
        image.Apply();
        if (image == _imageA && OtherImage(image) is { } b && b.View.Known)
        {
            b.View.CopyFrom(image.View, image.W, image.H, b.W, b.H);
            b.Apply();
        }
        if (image == _imageA)
            UpdateImageZoomUi();
        if (_minimapImage == image && MinimapPopup.IsOpen)
            UpdateMinimap();
    }

    /// <summary>Pinta la vista de una imagen y lleva la otra (comparando) a la misma zona y el mismo aumento relativo.</summary>
    private void ApplyLinked(ZoomedImage source)
    {
        source.Apply();
        if (OtherImage(source) is { } other && other.View.Known)
        {
            other.View.CopyFrom(source.View, source.W, source.H, other.W, other.H);
            other.Apply();
        }
        UpdateImageZoomUi();
        if (MinimapPopup.IsOpen)
            UpdateMinimap();
        _imageA.Surface.RefreshCursor();
        OtherImage(_imageA)?.Surface.RefreshCursor();
    }

    // ---- Rueda, teclas y animación ----

    // Ctrl + rueda sobre la imagen. Si la rueda venía de otro sitio (de hacer zoom en las barras, que también es Ctrl +
    // rueda), no amplía: OnVideoWheel ya alargó la espera.
    private void OnZoomWheel(ZoomedImage image, int delta)
    {
        if (image.Surface.CursorPoint() is { } p)
            OnZoomWheel(image, delta, Keyboard.Modifiers == ModifierKeys.Control, p.X, p.Y);
    }

    private void OnZoomWheel(ZoomedImage image, int delta, bool ctrl, double px, double py)
    {
        if (!ctrl || Environment.TickCount64 - _lastWheelElsewhere < WheelElsewhereGraceMs)
            return;
        ZoomImageWheel(image, delta, px, py);
    }

    /// <summary>Lo que hace una muesca (delta 120) de Ctrl + rueda en (px, py) de la imagen.</summary>
    private void ZoomImageWheel(ZoomedImage image, int delta, double px, double py)
    {
        if (!image.View.Known || delta == 0)
            return;
        HideZoomHint();
        ZoomImageBy(image, Math.Pow(ZoomNotch, delta / 120.0), px, py);
    }

    /// <summary>Amplía (factor &gt; 1) o aleja dejando quieto el punto (px, py) de la imagen; alejando, para en la entera.</summary>
    private void ZoomImageBy(ZoomedImage image, double factor, double px, double py)
    {
        var view = image.View;
        if (!view.Known)
            return;
        var (w, h) = (image.W, image.H);
        var fit = view.FitScale(w, h);
        // Seguido de otra muesca, desde donde iba a llegar la anterior.
        var from = _zoomAnimation is { } running && running.Image == image ? running.ToFit ? fit : running.To : image.EffectiveScale;
        // Alejando: la imagen entera es el tope (más pequeña solo se ve con el tamaño real de un vídeo pequeño).
        if (factor < 1 && from <= fit * 1.0005)
            return;
        var to = from * factor;
        var toFit = factor < 1 ? to <= fit * 1.0005 : Math.Abs(to / fit - 1) < 0.0005;
        ZoomImageTo(image, toFit ? fit : Math.Min(to, view.MaxScale(w, h)), toFit, px, py);
    }

    /// <summary>Al aumento "scale" (o a la imagen entera) dejando quieto el punto (px, py), animado si los paneles lo van.</summary>
    private void ZoomImageTo(ZoomedImage image, double scale, bool toFit, double px, double py)
    {
        var view = image.View;
        if (!view.Known)
            return;
        var (w, h) = (image.W, image.H);
        var (u, v) = view.ImagePoint(px, py, w, h);
        var animation = new ZoomAnimation
        {
            Image = image, From = image.EffectiveScale, To = scale, ToFit = toFit,
            U = Math.Clamp(u, 0, 1), V = Math.Clamp(v, 0, 1), Px = px, Py = py,
        };
        if (!Reveal.Animate || _zoomInstant)
        {
            StopZoomAnimation();
            SetZoomStep(animation, 1);
            ShowMinimap(image);
            return;
        }
        if (_zoomAnimation == null)
            CompositionTarget.Rendering += OnZoomAnimationFrame;
        _zoomAnimation = animation;
        ShowMinimap(image);
        OnZoomAnimationFrame(null, EventArgs.Empty);
    }

    private void OnZoomAnimationFrame(object? sender, EventArgs e)
    {
        if (_zoomAnimation is not { } animation)
            return;
        var t = Math.Min(1, animation.Clock.Elapsed.TotalMilliseconds / ZoomAnimationMs);
        if (t >= 1)
            StopZoomAnimation();
        SetZoomStep(animation, t);
    }

    // Un paso de la animación (t de 0 a 1): el aumento, en escala logarítmica con frenada al final; el punto, quieto.
    private void SetZoomStep(ZoomAnimation a, double t)
    {
        var image = a.Image;
        var view = image.View;
        var (w, h) = (image.W, image.H);
        if (!view.Known || w <= 0 || h <= 0)
            return;
        var to = a.ToFit ? view.FitScale(w, h) : a.To;
        var k = 1 - Math.Pow(1 - t, 3);
        var scale = Math.Exp(Math.Log(a.From) + (Math.Log(to) - Math.Log(a.From)) * k);
        view.Smooth = t < 1;
        if (t >= 1 && a.ToFit)
            view.SetFit();
        else
            view.Set(scale, a.U - (a.Px - w / 2.0) / (scale * view.DisplayWidth), a.V - (a.Py - h / 2.0) / (scale * view.DisplayHeight),
                w, h, allowBelowFit: true);
        ApplyLinked(image);
    }

    private void StopZoomAnimation()
    {
        if (_zoomAnimation == null)
            return;
        CompositionTarget.Rendering -= OnZoomAnimationFrame;
        var image = _zoomAnimation.Image;
        _zoomAnimation = null;
        if (image.View.Smooth)
        {
            image.View.Smooth = false;
            ApplyLinked(image);
        }
    }

    /// <summary>Imagen entera (Ctrl + 0, menú, botón central en el botón de zoom).</summary>
    private void ImageFit()
    {
        if (!_imageA.View.Known || _imageA.View.IsFit && _zoomAnimation == null)
            return;
        ZoomImageTo(_imageA, _imageA.View.FitScale(_imageA.W, _imageA.H), toFit: true, _imageA.W / 2.0, _imageA.H / 2.0);
    }

    /// <summary>A un aumento fijo (1 = tamaño real) desde el centro de lo que se ve.</summary>
    private void ImageZoomPreset(double scale)
    {
        if (!_imageA.View.Known)
            return;
        ZoomImageTo(_imageA, scale, toFit: false, _imageA.W / 2.0, _imageA.H / 2.0);
    }

    // Ctrl + 0 / 1 / «+» / «−». Las demás teclas (y soltar o mantener Ctrl) van al rótulo.
    private bool HandleImageZoomKey(Key key)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _duration <= 0)
            return false;
        switch (key)
        {
            case Key.D0 or Key.NumPad0:
                ImageFit();
                return true;
            case Key.D1 or Key.NumPad1:
                ImageZoomPreset(1);
                return true;
            case Key.OemPlus or Key.Add:
                ZoomImageBy(_imageA, ZoomNotch, _imageA.W / 2.0, _imageA.H / 2.0);
                return true;
            case Key.OemMinus or Key.Subtract:
                ZoomImageBy(_imageA, 1 / ZoomNotch, _imageA.W / 2.0, _imageA.H / 2.0);
                return true;
        }
        return false;
    }

    // ---- Cursor y rótulo al pulsar Ctrl ----

    private void OnZoomPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl)
        {
            if (e.IsRepeat)
                return;
            RefreshImageCursors();
            if (!ZoomHintPopup.IsOpen)
                _zoomHintTimer.Start();
            return;
        }
        // Otra tecla (Ctrl + algo): es un atajo, no hace falta el rótulo.
        _zoomHintTimer.Stop();
        HideZoomHint();
    }

    private void OnZoomPreviewKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is not (Key.LeftCtrl or Key.RightCtrl))
            return;
        _zoomHintTimer.Stop();
        HideZoomHint();
        RefreshImageCursors();
    }

    private void RefreshImageCursors()
    {
        _imageA.Surface.RefreshCursor();
        OtherImage(_imageA)?.Surface.RefreshCursor();
    }

    private ZoomedImage? ImageUnderCursor()
    {
        if (_imageA.Surface.CursorOver())
            return _imageA;
        return OtherImage(_imageA) is { } b && b.Surface.CursorOver() ? b : null;
    }

    private void ShowZoomHint()
    {
        _zoomHintTimer.Stop();
        if (Keyboard.Modifiers != ModifierKeys.Control || !IsActive || Mouse.LeftButton == MouseButtonState.Pressed
            || ImageUnderCursor() is not { } image || !image.View.Known)
            return;
        ZoomHintText.Text = image.CanPan ? S.ImageZoomHint : S.ImageZoomHintFit;
        ZoomHintPopup.PlacementTarget = image.Area;
        PlaceZoomHint(image);
        ZoomHintPopup.IsOpen = true;
        _zoomHintFollow.Start();
    }

    // Junto al cursor (abajo a la derecha), sin salirse de la imagen.
    private void PlaceZoomHint(ZoomedImage image)
    {
        if (!GetCursorPosition(out var screen) || PresentationSource.FromVisual(image.Area) == null)
            return;
        var at = image.Area.PointFromScreen(new Point(screen.X, screen.Y));
        var box = (FrameworkElement)ZoomHintPopup.Child;
        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = box.DesiredSize;
        var x = at.X + 18;
        var y = at.Y + 22;
        if (x + size.Width > image.Area.ActualWidth - 4)
            x = at.X - size.Width - 8;
        if (y + size.Height > image.Area.ActualHeight - 4)
            y = at.Y - size.Height - 8;
        ZoomHintPopup.HorizontalOffset = Math.Max(4, x);
        ZoomHintPopup.VerticalOffset = Math.Max(4, y);
    }

    private void FollowZoomHint()
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || !IsActive || ImageUnderCursor() is not { } image)
        {
            HideZoomHint();
            return;
        }
        if (ZoomHintPopup.PlacementTarget != image.Area)
            ZoomHintPopup.PlacementTarget = image.Area;
        ZoomHintText.Text = image.CanPan ? S.ImageZoomHint : S.ImageZoomHintFit;
        PlaceZoomHint(image);
    }

    private void HideZoomHint()
    {
        _zoomHintFollow.Stop();
        ZoomHintPopup.IsOpen = false;
    }

    // ---- Botón de zoom ----

    private void UpdateImageZoomUi()
    {
        var view = _imageA.View;
        var zoomed = !view.IsFit && view.Known;
        ImageZoomGlyph.Visibility = zoomed ? Visibility.Collapsed : Visibility.Visible;
        ImageZoomText.Visibility = zoomed ? Visibility.Visible : Visibility.Collapsed;
        if (zoomed)
        {
            ImageZoomText.Text = S.ZoomPercent(ZoomPercent(_imageA));
            ImageZoomText.Foreground = SpeedChangedBrush;
        }
        ImageZoomButton.Background = zoomed ? SpeedChangedBack : Brushes.Transparent;
    }

    private static int ZoomPercent(ZoomedImage image) => (int)Math.Round(image.EffectiveScale * 100);

    private void OnImageZoomButtonClick(object sender, RoutedEventArgs e) => ShowImageZoomMenu();

    private ContextMenu ShowImageZoomMenu()
    {
        var view = _imageA.View;
        var menu = new ContextMenu { PlacementTarget = ImageZoomButton, Placement = PlacementMode.Top };
        var known = view.Known && _duration > 0;
        var fit = new MenuItem { Header = S.ImageFit, InputGestureText = $"{S.KeyCtrl}+0", IsCheckable = true, IsChecked = view.IsFit, IsEnabled = known };
        fit.Click += (_, _) => ImageFit();
        menu.Items.Add(fit);
        var real = new MenuItem { Header = S.ImageRealSize, InputGestureText = $"{S.KeyCtrl}+1", IsCheckable = true,
            IsChecked = !view.IsFit && Math.Abs(view.Scale - 1) < 1e-6, IsEnabled = known };
        real.Click += (_, _) => ImageZoomPreset(1);
        menu.Items.Add(real);
        menu.Items.Add(new Separator());
        foreach (var preset in ZoomPresets)
        {
            var item = new MenuItem { Header = S.ZoomPercent((int)(preset * 100)), IsCheckable = true,
                IsChecked = !view.IsFit && Math.Abs(view.Scale - preset) < 1e-6, IsEnabled = known };
            item.Click += (_, _) => ImageZoomPreset(preset);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
        return menu;
    }

    private void OnImageZoomButtonWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_imageA.View.Known && _duration > 0)
            ZoomImageBy(_imageA, Math.Pow(ZoomNotch, e.Delta / 120.0), _imageA.W / 2.0, _imageA.H / 2.0);
    }

    private void OnImageZoomButtonMiddle(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
            return;
        ImageFit();
        e.Handled = true;
    }

    /// <summary>En el menú de la imagen, ampliada: volver a verla entera.</summary>
    private void AddImageFitItem(ContextMenu menu)
    {
        if (_imageA.View.IsFit || !_imageA.View.Known)
            return;
        var item = new MenuItem { Header = S.ImageFit, InputGestureText = $"{S.KeyCtrl}+0" };
        item.Click += (_, _) => ImageFit();
        menu.Items.Add(item);
    }

    // ---- Minimapa ----

    /// <summary>Enseña el minimapa de esa imagen (si está ampliada) un rato: lo que se ve dentro de la imagen entera.</summary>
    private void ShowMinimap(ZoomedImage image)
    {
        if (image.View.IsFit || !image.View.Known)
        {
            if (_minimapImage == image)
                HideMinimap();
            return;
        }
        var opening = !MinimapPopup.IsOpen || _minimapImage != image;
        _minimapImage = image;
        if (opening)
        {
            var view = image.View;
            var aspect = view.DisplayWidth / (double)view.DisplayHeight;
            MinimapFrame.Width = aspect >= 1 ? 200.0 : Math.Max(40, 140 * aspect);
            MinimapFrame.Height = aspect >= 1 ? Math.Max(40, 200 / aspect) : 140.0;
            MinimapPopup.PlacementTarget = image.Area;
        }
        UpdateMinimap();
        MinimapBox.BeginAnimation(OpacityProperty, null);
        MinimapBox.Opacity = 1;
        if (!MinimapPopup.IsOpen)
            MinimapPopup.IsOpen = true;
        _minimapTimer.Stop();
        _minimapTimer.Start();
    }

    private void UpdateMinimap()
    {
        if (_minimapImage is not { } image)
            return;
        var view = image.View;
        var area = view.VisibleArea(image.W, image.H);
        var (fw, fh) = (MinimapFrame.Width, MinimapFrame.Height);
        Canvas.SetLeft(MinimapView, area.X0 * fw);
        Canvas.SetTop(MinimapView, area.Y0 * fh);
        MinimapView.Width = Math.Max(3, area.Width * fw);
        MinimapView.Height = Math.Max(3, area.Height * fh);
        MinimapText.Text = S.ZoomPercent(ZoomPercent(image));
        UpdateMinimapThumbnail(image);
        MinimapBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        MinimapPopup.HorizontalOffset = Math.Max(0, image.Area.ActualWidth - MinimapBox.DesiredSize.Width - 12);
        MinimapPopup.VerticalOffset = 12;
    }

    // La imagen del minimapa: el frame que se ve, de la caché de la tarjeta. Si no está (reproduciendo, o sin motor), solo
    // el recuadro.
    private void UpdateMinimapThumbnail(ZoomedImage image)
    {
        var time = image == _imageA ? _nav.CurrentTime : _compare?.Nav.CurrentTime ?? 0;
        if (_minimapThumb is { } last && last.Image == image && Math.Abs(last.Time - time) < 1e-6)
            return;
        _minimapThumb = (image, time);
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (image.Engine?.Thumbnail(time, Math.Max(64, (int)Math.Round(MinimapFrame.Width * dpi))) is { } thumb)
        {
            var bitmap = BitmapSource.Create(thumb.Width, thumb.Height, 96, 96, PixelFormats.Bgra32, null, thumb.Pixels, thumb.Width * 4);
            bitmap.Freeze();
            MinimapImage.Source = bitmap;
        }
        else
        {
            MinimapImage.Source = null;
        }
    }

    private void OnMinimapTimer()
    {
        if (_minimapDragging || MinimapBox.IsMouseOver || ImageZoomButton.IsMouseOver && !_imageA.View.IsFit)
            return;
        _minimapTimer.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            if (MinimapBox.Opacity <= 0.01)
                HideMinimap();
        };
        MinimapBox.BeginAnimation(OpacityProperty, fade);
    }

    private void HideMinimap()
    {
        _minimapTimer.Stop();
        EndMinimapDrag();
        MinimapBox.BeginAnimation(OpacityProperty, null);
        MinimapPopup.IsOpen = false;
        _minimapImage = null;
        _minimapThumb = null;
    }

    private void OnMinimapMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_minimapImage == null)
            return;
        _minimapDragging = true;
        StopZoomAnimation();
        MinimapBox.CaptureMouse();
        MoveFromMinimap(e);
        e.Handled = true;
    }

    private void OnMinimapMouseMove(object sender, MouseEventArgs e)
    {
        if (_minimapDragging)
            MoveFromMinimap(e);
    }

    private void OnMinimapMouseUp(object sender, MouseButtonEventArgs e)
    {
        MinimapBox.ReleaseMouseCapture();
        EndMinimapDrag();
    }

    private void EndMinimapDrag()
    {
        if (!_minimapDragging)
            return;
        _minimapDragging = false;
        if (_minimapImage is { } image)
        {
            image.View.Smooth = false;
            ApplyLinked(image);
        }
    }

    private void MoveFromMinimap(MouseEventArgs e)
    {
        if (_minimapImage is not { } image)
            return;
        var p = e.GetPosition(MinimapFrame);
        image.View.Smooth = true;
        image.View.CenterOn(Math.Clamp(p.X / MinimapFrame.Width, 0, 1), Math.Clamp(p.Y / MinimapFrame.Height, 0, 1), image.W, image.H);
        ApplyLinked(image);
        MinimapBox.BeginAnimation(OpacityProperty, null);
        MinimapBox.Opacity = 1;
    }
}
