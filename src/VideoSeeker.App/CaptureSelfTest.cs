using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using VideoSeeker.App.Data;

namespace VideoSeeker.App;

/// <summary>
/// Capturas para la tienda (VIDEOSEEKER_SELFTEST=capturas, con «Sprite Fright», de la Blender Foundation, CC-BY): monta
/// una escena por función con la ventana en 1920 × 960 (contando la barra de título) y guarda lo que se ve en pantalla de
/// cada una en selftest-captura-NN-nombre.png (el script las deja en resultados\capturas\&lt;idioma&gt;;
/// scripts/msix/tienda/componer-capturas.py les pone encima la franja con el texto). Los bookmarks y las etiquetas son
/// datos de prueba (en el idioma de la interfaz) en una colección propia de los datos de prueba, que se borra al empezar.
/// Los planos de la tira de la carpeta y la versión con otro color para comparar se cortan de la película con ffmpeg, en
/// los datos de prueba (la primera vez). Si encima de la ventana hay algo de otro programa, no guarda esa captura (sería
/// un fallo).
/// </summary>
public partial class MainWindow
{
    public static bool CaptureSelfTestEnabled => Environment.GetEnvironmentVariable("VIDEOSEEKER_SELFTEST") == "capturas";

    private const string CaptureCollection = "Sprite Fright";

    // Lo que escribiría alguien que estudia la animación de la película, en cada idioma: etiquetas, bookmarks, el nombre
    // del nuevo, la carpeta de los planos, cómo se llama cada plano y la versión con otro color.
    private sealed record CaptureTexts(string[] Labels, string[] Bookmarks, string NewName, string Folder, string Shot, string Regraded);

    private static CaptureTexts CaptureTextsFor(string language) => language switch
    {
        "en" => new(["Animation", "Expression", "Review"],
            ["shot 3 – glance at the snail", "left foot contact", "bat swing arc", "shot 12 – eye line", "throw anticipation",
             "spray – check timing", "sprite walk cycle", "check Rex's expression", "lip sync", "elder close-up"],
            "group reaction", "Sprite Fright - shots", "shot", "new grade"),
        "fr" => new(["Animation", "Expression", "À revoir"],
            ["plan 3 – regard vers l'escargot", "contact pied gauche", "arc de la batte", "plan 12 – regard", "anticipation du lancer",
             "spray – vérifier le timing", "cycle de marche sprite", "revoir l'expression de Rex", "synchro labiale", "gros plan de l'ancien"],
            "réaction du groupe", "Sprite Fright - plans", "plan", "nouvel étalonnage"),
        "de" => new(["Animation", "Mimik", "Prüfen"],
            ["Einst. 3 – Blick zur Schnecke", "Kontakt linker Fuß", "Schlagbogen", "Einst. 12 – Blick", "Wurf-Antizipation",
             "Spray – Timing prüfen", "Sprite-Laufzyklus", "Rex' Mimik prüfen", "Lippensynchronität", "Nahaufnahme Ältester"],
            "Gruppenreaktion", "Sprite Fright - Einstellungen", "Einstellung", "neue Farbkorrektur"),
        "it" => new(["Animazione", "Espressione", "Da rivedere"],
            ["inq. 3 – sguardo alla lumaca", "contatto piede sx", "arco della mazza", "inq. 12 – sguardo",
             "anticipazione lancio", "spray – controllare timing", "ciclo camminata sprite", "rivedere espressione Rex",
             "sincronizzazione labiale", "primo piano anziano"],
            "reazione del gruppo", "Sprite Fright - inquadrature", "inquadratura", "nuovo colore"),
        "pt-BR" => new(["Animação", "Expressão", "Revisar"],
            ["plano 3 – olhar para o caracol", "contato pé esq.", "arco do taco", "plano 12 – olhar", "antecipação do arremesso",
             "spray – revisar timing", "ciclo de caminhada sprite", "revisar expressão do Rex", "sincronia labial", "close do ancião"],
            "reação do grupo", "Sprite Fright - planos", "plano", "cor nova"),
        _ => new(["Animación", "Expresión", "Revisar"],
            ["toma 3 – mirada al caracol", "contacto pie izq.", "arco del bate", "toma 12 – mirada", "anticipación lanzamiento",
             "spray – revisar timing", "ciclo de paso sprite", "revisar expresión Rex", "sincronía labial", "primer plano anciano"],
            "reacción del grupo", "Sprite Fright - planos", "plano", "color nuevo"),
    };

    // Inicio, fin y etiqueta (índice en Labels; -1, sin etiqueta y con color propio) de cada bookmark, en segundos.
    private static readonly (double Start, double End, int Label)[] CaptureBookmarks =
    [
        (16.0, 19.5, 1), (25.0, 28.0, 0), (30.0, 33.5, -1), (64.0, 67.5, 1), (83.0, 85.5, 0),
        (86.0, 88.0, 2), (168.0, 171.5, 0), (180.0, 184.5, 2), (211.0, 214.5, 2), (232.0, 236.0, 1),
    ];

    // Dónde empieza cada plano de la tira de la carpeta (6 s cada uno), y lo que se ha visto y los bookmarks de cada uno.
    private static readonly (double Start, double Seen, int Bookmarks)[] CaptureShots =
    [
        (15, 1, 2), (25, 1, 3), (55, 0.6, 0), (85, 1, 1), (105, 0.35, 0), (165, 1, 4), (185, 0, 0), (205, 0.8, 2),
        (325, 0, 0), (525, 0, 0),
    ];
    private const double CaptureShotLength = 6;
    private const int CaptureComparedShot = 5; // el de la mariposa (165 s): mucho color, se ve bien el cambio
    // La línea de la cortinilla corta al personaje de la seta por la mitad: así se ve qué hace.
    private const double CaptureWipeAt = 0.40;

    private async Task RunCaptureSelfTest()
    {
        var clock = Stopwatch.StartNew();
        var lines = new List<string>();
        var failures = 0;
        void Log(string text) => lines.Add($"{DateTime.Now:HH:mm:ss.fff} {text}");
        void Check(bool ok, string what)
        {
            Log((ok ? "OK    " : "FALLO ") + what);
            if (!ok)
                failures++;
        }
        var language = Environment.GetEnvironmentVariable("VIDEOSEEKER_UILANG") ?? "es";
        var texts = CaptureTextsFor(language);
        string Png(string name) => Path.Combine(_store.Folder, $"selftest-captura-{name}.png");
        string? shotsToDelete = null;

        try
        {
            // Solo con los datos de prueba: la colección se borra y se vuelve a crear.
            if (!Path.GetFullPath(_store.Folder).Contains("selftest", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"la carpeta de datos no es la de prueba ({_store.Folder})");
            while (_bookmarks == null || _duration <= 0)
                await Task.Delay(100);
            for (var i = 0; i < 300 && _frameIndex == null; i++)
                await Task.Delay(100);
            Check(_frameIndex != null, "índice de frames listo (número de frame exacto)");
            _nav.Pause();
            var movie = _currentPath!;
            Log($"vídeo de {_duration:0.0} s a {Fps:0.###} fps; idioma {language}");

            // Los planos (y el comparado con otro color), cortados de la película la primera vez.
            // En Vídeos públicos y no en los datos de prueba: la tira enseña la ruta entera de la carpeta.
            var shotsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonVideos), texts.Folder);
            shotsToDelete = shotsFolder;
            var shots = CaptureShots.Select((_, i) => Path.Combine(shotsFolder, $"{texts.Shot} {i + 1:00}.mp4")).ToArray();
            var regraded = Path.Combine(_store.Folder, "tienda", language, $"{texts.Shot} {CaptureComparedShot + 1:00} - {texts.Regraded}.mp4");
            var made = Stopwatch.StartNew();
            Directory.CreateDirectory(shotsFolder);
            Directory.CreateDirectory(Path.GetDirectoryName(regraded)!);
            for (var i = 0; i < shots.Length; i++)
                if (!File.Exists(shots[i]))
                    await CutShot(movie, CaptureShots[i].Start, shots[i], null);
            if (!File.Exists(regraded))
                await CutShot(movie, CaptureShots[CaptureComparedShot].Start, regraded,
                    "eq=saturation=0.6:contrast=1.08:gamma=0.97,colorbalance=rs=-0.10:gs=0.0:bs=0.14:rm=-0.08:bm=0.10");
            Check(shots.All(File.Exists) && File.Exists(regraded), $"planos de prueba en {made.ElapsedMilliseconds} ms ({shotsFolder})");
            // En orden, el primero a la izquierda.
            var now = DateTime.Now;
            for (var i = 0; i < shots.Length; i++)
                File.SetLastWriteTime(shots[i], now.AddMinutes(-i));

            var folder = BookmarkCollections.PathOf(_store, CaptureCollection);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            var palette = new[] { "#2EC8D6", "#8E6CEF", "#F76B15" };
            var labelIds = texts.Labels.Select(_ => BookmarkLabels.NewId()).ToArray();
            BookmarkLabels.Modify(_store, CaptureCollection, file =>
            {
                for (var i = 0; i < texts.Labels.Length; i++)
                    file.Labels.Add(new BookmarkLabel { Id = labelIds[i], Name = texts.Labels[i], Color = palette[i] });
            });
            SetCollection(CaptureCollection, announce: false);
            ScopeThis.IsChecked = true;
            var settings = _store.Settings;
            settings.HoverPreview = true;
            settings.ShowBookmarkMarks = true;
            settings.RepeatLastLabel = false;
            settings.ZoomFilmstrip = true;
            settings.CompareHintSeen = true;
            settings.CompareWipe = false;
            settings.ComparePlacement = "right";
            ApplySettings();
            ShowFolderStrip(false);
            var set = _bookmarks!;
            var grid = Zoom.Grid;
            var added = new List<Bookmark>();
            for (var i = 0; i < CaptureBookmarks.Length; i++)
            {
                var (start, end, label) = CaptureBookmarks[i];
                added.Add(set.Add(texts.Bookmarks[i], grid.Snap(start), grid.Snap(end), label < 0 ? "#A8D84E" : palette[label],
                    label < 0 ? null : labelIds[label]));
            }
            Check(set.Items.Count == CaptureBookmarks.Length, $"{set.Items.Count} bookmarks de prueba");

            PlaceForCapture(Log);
            if (PanelOpen)
                ShowPanel(false);
            _loopVideo = false;
            _loopRange = true;
            ApplyLoop();
            UpdateLoopButtons();

            async Task Show(double time, int waitMs = 2500)
            {
                _nav.SeekTo(Zoom.Grid.Snap(time));
                await Task.Delay(waitMs);
            }

            async Task Capture(string name)
            {
                Activate();
                // La ventana va siempre encima y al activarla tapa las ventanas emergentes abiertas: se suben otra vez.
                foreach (var popup in new[] { NamePopup, PeekPopup, HoverPopup, MinimapPopup })
                    if (popup.IsOpen && popup.Child != null && PresentationSource.FromVisual(popup.Child) is HwndSource source)
                        SetWindowPos(source.Handle, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                await Task.Delay(400);
                await WaitUntilUncovered(Log);
                var ok = CaptureWindow(Png(name), Log);
                Check(ok, $"captura {name}");
            }

            async Task Hover(Controls.TimelineBar bar, double time, string what)
            {
                bar.SimulateHover(bar.TrackPoint(Zoom.Grid.Snap(time)));
                for (var i = 0; i < 100 && !(PeekPopup.IsOpen && _peekExact && PeekImage.Source != null); i++)
                    await Task.Delay(50);
                Check(PeekPopup.IsOpen && _peekExact, $"vistazo abierto con su frame ({what})");
                await Task.Delay(300);
            }

            async Task<bool> Until(Func<bool> condition, int timeoutMs)
            {
                var wait = Stopwatch.StartNew();
                while (!condition())
                {
                    if (wait.ElapsedMilliseconds > timeoutMs)
                        return false;
                    await Task.Delay(50);
                }
                return true;
            }

            async Task OpenAndWait(string path)
            {
                OpenByHand(path);
                Check(await Until(() => string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase) && _duration > 0
                    && Math.Abs(_duration - CaptureShotLength) < 1 && _engine != null, 15000), $"abierto {Path.GetFileName(path)}");
                await Task.Delay(1500);
                _nav.Pause();
            }

            // 01, la primera que se ve en la tienda, scrubbing: parado en mitad del golpe del bate, con la zona ampliada
            // (2,5 s, en bucle) y su tira de miniaturas, y el frame exacto bajo el ratón en la barra ampliada.
            SetFreeZoom((grid.Snap(28.5), grid.Snap(31.0)), animate: false);
            await Show(29.5, 4000);
            ReturnFocusToVideo();
            Check(await Until(() => _filmstrip.WantedCount > 0 && _filmstrip.MissingCount == 0, 30000),
                $"tira de miniaturas de la barra ampliada llena ({_filmstrip.WantedCount})");
            await Hover(Zoom, 30.35, "barra ampliada");
            await Capture("01-scrubbing");
            Zoom.SimulateLeave();
            CloseZone();

            // 02, bookmarks: el panel y una zona libre guardándose como bookmark, con el cuadro del nombre y su etiqueta.
            ShowPanel(true);
            SetFreeZoom((grid.Snap(176.5), grid.Snap(179.75)), animate: false);
            await Show(178.0, 3000);
            AddBookmark();
            for (var i = 0; i < 20 && !NamePopup.IsOpen; i++)
                await Task.Delay(100);
            await Task.Delay(300);
            var newId = _naming?.Id;
            // Como si ya se hubiera escrito el nombre y elegido la etiqueta (y el panel lo enseñara ya así).
            if (newId != null)
                set.Update(newId, b => { b.Name = texts.NewName; b.Label = labelIds[1]; });
            ChooseNamingLabel(labelIds[1]);
            NameBox.Text = texts.NewName;
            NameBox.Select(NameBox.Text.Length, 0);
            await Task.Delay(1500); // miniaturas del panel
            Check(NamePopup.IsOpen, "cuadro del nombre abierto");
            await Capture("02-bookmarks");
            CloseNaming(commit: false);
            if (newId != null && set.Find(newId) != null)
                set.Remove(newId);
            CloseZone();
            ShowPanel(false);
            Select(null);

            // 03, vistazo: parado en un plano y, al pasar el ratón por la barra, el frame de otro muy distinto.
            await Show(55.0, 3000);
            ReturnFocusToVideo();
            await Hover(Seek, 166.5, "barra principal");
            await Capture("03-vistazo");
            Seek.SimulateLeave();

            // 06, ampliar la imagen: un ojo de la niña (19 s), con el minimapa.
            await Show(19.0, 3000);
            ReturnFocusToVideo();
            var image = _imageA;
            Check(await Until(() => image.View.Known, 5000), "tamaño de la imagen conocido");
            _zoomInstant = true;
            var (u, v) = (0.43, 0.40);
            var fit = image.View.FitScale(image.W, image.H);
            // El punto (u, v) de la imagen, en la ventana, con la imagen entera centrada.
            var (shownW, shownH) = (image.View.VideoWidth * fit, image.View.VideoHeight * fit);
            var (px, py) = ((image.W - shownW) / 2 + u * shownW, (image.H - shownH) / 2 + v * shownH);
            ZoomImageTo(image, fit * 3.5, false, px, py);
            _minimapTimer.Stop();
            await Task.Delay(2000);
            ShowMinimap(image);
            _minimapTimer.Stop();
            await Task.Delay(500);
            Check(MinimapPopup.IsOpen && !image.View.IsFit, $"imagen ampliada al {image.EffectiveScale * 100:0} % con el minimapa");
            await Capture("06-ampliar");
            _zoomInstant = false;
            ImageFit();
            HideMinimap();
            await Task.Delay(500);

            // 07, exportar a cámara lenta: el cuadro sobre la ventana, con el tramo del bate marcado y la vista previa.
            var bat = added[2];
            SetFreeZoom((bat.Start, bat.End!.Value), animate: false);
            Select(bat.Id);
            await Show(bat.Start + 0.4, 2500);
            ReturnFocusToVideo();
            var (speedWindow, _) = BuildSpeedExportDialog(_currentPath!, bat.Start, bat.End!.Value, bat.Name);
            speedWindow.Show();
            await Task.Delay(500);
            if (SpeedExportDialog is { } dialog)
            {
                dialog.Slider.Value = Math.Log(0.25);
                VideoSeeker.Playback.MpvPlayer? preview = null;
                for (var i = 0; i < 100 && (preview = dialog.Preview()) == null; i++)
                    await Task.Delay(100);
                await Task.Delay(800);
                dialog.Seek(0.35);
                await Task.Delay(1200);
                Check(preview != null, $"vista previa abierta ({dialog.Speed.Text}×, {dialog.Length.Text})");
                speedWindow.Activate();
                await Task.Delay(400);
                await WaitUntilUncovered(Log);
                Check(CaptureWindow(Png("07-exportar"), Log), "captura 07-exportar");
            }
            else
            {
                Check(false, "el cuadro de exportar a otra velocidad se abre");
            }
            speedWindow.Close();
            SpeedExportDialog = null;
            await Task.Delay(500);
            _nav.Pause();
            Select(null);
            CloseZone();

            // 05, la tira de la carpeta: los diez planos, con el cuarto abierto (recuadrado) y el vistazo de otro.
            await OpenAndWait(shots[3]);
            ApplyFolderThumbSize(112);
            ShowFolderStrip(true);
            Check(await Until(() => _folderItems.Count == shots.Length && !FolderReveal.Animating
                && _folderItems.All(i => i.Thumb != null), 30000), $"tira con los {_folderItems.Count} planos y sus miniaturas");
            for (var i = 0; i < shots.Length; i++)
                if (_folderItems.FirstOrDefault(item => string.Equals(item.Path, shots[i], StringComparison.OrdinalIgnoreCase)) is { } card)
                {
                    // Lo que se ve si ya se han revisado (los bookmarks de cada uno son de otra colección).
                    card.Progress = CaptureShots[i].Seen;
                    card.Bookmarks = CaptureShots[i].Bookmarks;
                }
            await Show(2.0, 2000);
            ReturnFocusToVideo();
            if (_folderItems.FirstOrDefault(item => string.Equals(item.Path, shots[5], StringComparison.OrdinalIgnoreCase)) is { } peeked)
            {
                PeekFolderItem(peeked, 0);
                await Task.Delay(400);
                PeekFolderItem(peeked, 6);
                Check(await Until(() => peeked.PeekImage != null && peeked.PeekIndex == 6, 15000), "vistazo de una tarjeta");
                await Task.Delay(1500);
                PeekFolderItem(peeked, 6);
                await Task.Delay(300);
            }
            await Capture("05-carpeta");
            EndFolderPeek();
            ShowFolderStrip(false);
            await Task.Delay(800);

            // 04, comparar: el plano y su versión con otro color, sincronizados, con la cortinilla en medio.
            await OpenAndWait(shots[CaptureComparedShot]);
            await Show(3.2, 1500);
            settings.CompareWipe = true;
            settings.CompareWipePosition = CaptureWipeAt;
            OpenCompare(regraded, _nav.CurrentTime);
            Check(await Until(() => _compare is { Ready: true } p && p.Engine?.Ready != false, 20000), "comparación abierta");
            await Task.Delay(1500);
            _sync?.Lock();
            await Task.Delay(500);
            SetWipePosition(CaptureWipeAt);
            await Show(3.2, 2500);
            ReturnFocusToVideo();
            Check(_sync is { Locked: true } && settings.CompareWipe, "sincronizados y con cortinilla");
            await Capture("04-comparar");
            CloseCompare(immediate: true);
            settings.CompareWipe = false;
            // Suelta los planos para poder borrarlos.
            Open(movie);
            await Task.Delay(1500);
        }
        catch (Exception e)
        {
            Check(false, $"excepción: {e}");
        }
        Topmost = false;
        try
        {
            if (shotsToDelete != null && Directory.Exists(shotsToDelete))
                Directory.Delete(shotsToDelete, recursive: true);
        }
        catch (IOException e)
        {
            Log($"      no se ha podido borrar {shotsToDelete}: {e.Message}");
        }
        Log($"{clock.Elapsed.TotalSeconds:0.0} s");
        Log(failures == 0 ? "TODO OK" : $"{failures} FALLOS");
        File.WriteAllLines(Path.Combine(_store.Folder, "selftest.log"), lines);
        Close();
    }

    /// <summary>Corta "length" segundos de la película desde "start" en "path" (recodificado, al frame exacto).</summary>
    private static async Task CutShot(string movie, double start, string path, string? filter)
    {
        var ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        var vf = filter != null ? $"-vf \"{filter}\" " : "";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var video in new[] { "-c:v h264_nvenc -preset p5 -cq 19 -g 48", "-c:v libx264 -preset veryfast -crf 18 -g 48" })
        {
            var args = $"-hide_banner -loglevel error -y -ss {start.ToString(inv)} -i \"{movie}\" -t {CaptureShotLength.ToString(inv)} " +
                $"{vf}{video} -pix_fmt yuv420p -c:a aac -b:a 160k \"{path}\"";
            using var process = Process.Start(new ProcessStartInfo(ffmpeg, args) { CreateNoWindow = true, UseShellExecute = false })!;
            await process.WaitForExitAsync();
            if (process.ExitCode == 0 && File.Exists(path))
                return;
            File.Delete(path);
        }
    }

    // ---- Ventana de 1920 × 960 y captura de lo que se ve ----

    [StructLayout(LayoutKind.Sequential)]
    private struct CaptureRect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out CaptureRect value, int size);

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetCaptureAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool GetCaptureWindowRect(nint hwnd, out CaptureRect rect);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool SetCaptureWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hwnd, nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint item);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint dest, int x, int y, int width, int height, nint source, int sx, int sy, uint op);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetCloaked(nint hwnd, int attribute, out int value, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, System.Text.StringBuilder name, int size);

    // 960 de alto: encima va la franja de 120 px con el texto de cada captura (scripts/msix/tienda/componer-capturas.py).
    private const int CaptureWidth = 1920, CaptureHeight = 960;

    /// <summary>
    /// Una ventana visible de otro programa por encima de la principal que la pisa (también las transparentes, como
    /// los avisos de los programas de la tarjeta gráfica), descrita; null si no hay ninguna.
    /// </summary>
    private string? ForeignWindowOver(CaptureRect bounds)
    {
        var own = (uint)Environment.ProcessId;
        for (var hwnd = GetWindow(new WindowInteropHelper(this).Handle, 3 /* GW_HWNDPREV */); hwnd != 0; hwnd = GetWindow(hwnd, 3))
        {
            if (!IsWindowVisible(hwnd) || DwmGetCloaked(hwnd, 14 /* DWMWA_CLOAKED */, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
                continue;
            GetWindowThreadProcessId(hwnd, out var process);
            if (process == own || !GetCaptureWindowRect(hwnd, out var r))
                continue;
            if (r.Right <= bounds.Left || r.Left >= bounds.Right || r.Bottom <= bounds.Top || r.Top >= bounds.Bottom || r.Width <= 0 || r.Height <= 0)
                continue;
            var name = new System.Text.StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            string program;
            try { program = Process.GetProcessById((int)process).ProcessName; }
            catch (ArgumentException) { program = $"proceso {process}"; }
            return $"{program}, {name} en {r.Left},{r.Top} de {r.Width}×{r.Height}";
        }
        return null;
    }

    /// <summary>Espera (hasta 30 s) a que no haya nada de otro programa encima: los avisos se quitan solos.</summary>
    private async Task<bool> WaitUntilUncovered(Action<string> log)
    {
        string? last = null;
        for (var i = 0; i < 300; i++)
        {
            if (ForeignWindowOver(VisibleBounds()) is not { } foreign)
                return true;
            if (foreign != last)
                log($"      esperando a que se quite una ventana de otro programa: {foreign}");
            last = foreign;
            await Task.Delay(100);
        }
        return false;
    }

    // Lo que se ve de la ventana (sin los bordes invisibles para redimensionar).
    private CaptureRect VisibleBounds()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        return DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var r, Marshal.SizeOf<CaptureRect>()) == 0
            ? r : GetCaptureWindowRect(hwnd, out r) ? r : default;
    }

    /// <summary>Ventana normal, de 1920 × 960 visibles con la barra de título, centrada en la pantalla principal.</summary>
    private void PlaceForCapture(Action<string> log)
    {
        WindowState = WindowState.Normal;
        // Siempre encima mientras dura: si no, la ventana que se ponga delante (un navegador) estropea las capturas.
        Topmost = true;
        var hwnd = new WindowInteropHelper(this).Handle;
        // Esquinas rectas: si no, por las redondeadas se vería lo que haya detrás.
        var square = 1; // DWMWCP_DONOTROUND
        DwmSetCaptureAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref square, sizeof(int));
        var area = SystemParameters.WorkArea; // pantalla principal (en píxeles a 96 ppp)
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var (areaWidth, areaHeight) = ((int)(area.Width * dpi.DpiScaleX), (int)(area.Height * dpi.DpiScaleY));
        var x = (int)(area.Left * dpi.DpiScaleX) + Math.Max(0, (areaWidth - CaptureWidth) / 2);
        var y = (int)(area.Top * dpi.DpiScaleY) + Math.Max(0, (areaHeight - CaptureHeight) / 2);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            GetCaptureWindowRect(hwnd, out var outer);
            var visible = VisibleBounds();
            var (left, top) = (visible.Left - outer.Left, visible.Top - outer.Top);
            var (extraWidth, extraHeight) = (outer.Width - visible.Width, outer.Height - visible.Height);
            SetCaptureWindowPos(hwnd, 0, x - left, y - top, CaptureWidth + extraWidth, CaptureHeight + extraHeight, 0x0004 /* SWP_NOZORDER */);
            UpdateLayout();
        }
        var final = VisibleBounds();
        log($"ventana: {final.Width}×{final.Height} visibles en {final.Left},{final.Top} (ppp {dpi.PixelsPerInchX:0}); " +
            $"pantalla principal {areaWidth}×{areaHeight}");
        if (GetCursorPosition(out var cursor) && cursor.X >= final.Left && cursor.X < final.Right && cursor.Y >= final.Top && cursor.Y < final.Bottom)
            log("      el ratón está encima de la ventana: puede salir algo resaltado");
    }

    /// <summary>
    /// Guarda lo que se ve en pantalla en el rectángulo de la ventana (con sus menús, ventanas emergentes y la de ajustes).
    /// Antes mira que todo lo que hay encima sea de la app: si asoma otro programa, no guarda nada.
    /// </summary>
    private bool CaptureWindow(string path, Action<string> log)
    {
        var bounds = VisibleBounds();
        if (bounds.Width != CaptureWidth || bounds.Height != CaptureHeight)
            log($"      la ventana mide {bounds.Width}×{bounds.Height}, no {CaptureWidth}×{CaptureHeight}");
        if (ForeignWindowOver(bounds) is { } foreign)
        {
            log($"      encima de la ventana hay una de otro programa ({foreign}): no se guarda {Path.GetFileName(path)}");
            return false;
        }

        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, bounds.Width, bounds.Height);
        var old = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, bounds.Width, bounds.Height, screen, bounds.Left, bounds.Top, 0x00CC0020 | 0x40000000 /* SRCCOPY | CAPTUREBLT */);
            SelectObject(memory, old);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgr24, null, 0)));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);

    /// <summary>
    /// Guarda lo que pinta la ventana (con la imagen, que es una ventana hija), aunque la tape otro programa: lo compone
    /// Windows (PrintWindow con PW_RENDERFULLCONTENT). No salen los menús ni las ventanas emergentes.
    /// </summary>
    private bool CaptureWindowContent(string path, Action<string> log)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var bounds = VisibleBounds();
        if (!GetCaptureWindowRect(hwnd, out var whole) || bounds.Width <= 0 || bounds.Height <= 0)
            return false;
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, whole.Width, whole.Height);
        var old = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(hwnd, memory, 2 /* PW_RENDERFULLCONTENT */))
            {
                log($"      PrintWindow no ha podido guardar {Path.GetFileName(path)}");
                return false;
            }
            SelectObject(memory, old);
            // Sin los bordes invisibles para redimensionar.
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0,
                new Int32Rect(bounds.Left - whole.Left, bounds.Top - whole.Top, bounds.Width, bounds.Height),
                BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgr24, null, 0)));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }
    /// <summary>
    /// Una ventana cualquiera de la app, entera y con lo que pinta mpv en sus ventanas hijas (la vista previa del cuadro
    /// de exportar a otra velocidad), en PNG. Para las autopruebas; false si no se pudo.
    /// </summary>
    internal static bool PrintWindowTo(Window window, string path)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetCaptureWindowRect(hwnd, out var whole) || whole.Width <= 0 || whole.Height <= 0)
            return false;
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, whole.Width, whole.Height);
        var old = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(hwnd, memory, 2 /* PW_RENDERFULLCONTENT */))
                return false;
            SelectObject(memory, old);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgr24, null, 0)));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }
}
