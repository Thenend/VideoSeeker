using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VideoSeeker.App.Data;

namespace VideoSeeker.App;

/// <summary>
/// Prueba automática del explorador de carpetas (VIDEOSEEKER_SELFTEST=carpeta): en una carpeta temporal dentro de los
/// datos de prueba, con vídeos generados con ffmpeg y fechas puestas a mano, comprueba el orden (fecha, nombre), entrar
/// y subir, que la miniatura de un vídeo que empieza en negro no sale negra, que la segunda vez salen de la caché al
/// momento, que un clic abre y reproduce, Ctrl + Re Pág / Av Pág, que un archivo nuevo aparece solo y que la
/// reproducción no pierde frames mientras se hacen miniaturas de vídeos 4K (y cuánto tarda cada una). Fase 2: el
/// buscador y sus teclas, la miniatura elegida a mano (también tras renombrar el vídeo) y la vuelta a la automática, las
/// unidades y las carpetas recientes, y el vistazo de las tarjetas (orden, frames distintos, caché, tiempos en 1080p y
/// 4K reproduciendo). Guarda selftest-carpeta-*.png, borra las carpetas temporales y cierra.
/// </summary>
public partial class MainWindow
{
    public static bool FolderSelfTestEnabled => Environment.GetEnvironmentVariable("VIDEOSEEKER_SELFTEST") == "carpeta";

    private async Task RunFolderSelfTest()
    {
        var lines = new List<string>();
        var failures = 0;
        // También al momento en selftest-carpeta-progreso.log: si se queda colgada, se ve dónde.
        var progress = Path.Combine(_store.Folder, "selftest-carpeta-progreso.log");
        File.Delete(progress);
        void Log(string text)
        {
            lines.Add($"{DateTime.Now:HH:mm:ss.fff} {text}");
            File.AppendAllText(progress, lines[^1] + Environment.NewLine);
        }
        void Check(bool ok, string what)
        {
            Log((ok ? "OK    " : "FALLO ") + what);
            if (!ok)
                failures++;
        }
        async Task<bool> Until(Func<bool> condition, int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.ElapsedMilliseconds > timeoutMs)
                    return false;
                await Task.Delay(50);
            }
            return true;
        }
        string Names() => string.Join(" | ", _folderItems.Select(i => i.Name));

        while (_bookmarks == null || _duration <= 0)
            await Task.Delay(100);
        var mainVideo = Path.GetFullPath(_currentPath!);
        var s = _store.Settings;
        var saved = (s.FolderStripOpen, s.FolderSort, s.FolderSortDescending, s.FolderLast, s.FolderThumbHeight);
        var savedRecent = s.FolderRecent.ToList();
        var root = Path.Combine(_store.Folder, "selftest-carpeta");
        var root4k = root + "-4k";
        var rootGop = root + "-keyframes";
        var rootMany = root + "-muchos";
        var rootHard = root + "-dificiles";
        try
        {
            await Task.Delay(1000);
            // ---- Los vídeos de prueba ----
            foreach (var folder in new[] { root, root4k, rootGop, rootMany, rootHard })
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(rootHard);
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            Directory.CreateDirectory(root4k);
            Directory.CreateDirectory(rootGop);
            Directory.CreateDirectory(rootMany);
            var ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
            async Task Make(string args)
            {
                var info = new ProcessStartInfo(ffmpeg, "-hide_banner -loglevel error -y " + args) { CreateNoWindow = true, UseShellExecute = false };
                using var process = Process.Start(info)!;
                await process.WaitForExitAsync();
            }
            const string Encode = "-c:v libx264 -preset ultrafast -g 30 -pix_fmt yuv420p";
            var clock = Stopwatch.StartNew();
            await Make($"-f lavfi -i testsrc2=size=320x180:rate=30:duration=6 {Encode} \"{Path.Combine(root, "clip 1.mp4")}\"");
            File.Copy(Path.Combine(root, "clip 1.mp4"), Path.Combine(root, "clip 2.mp4"));
            await Make($"-f lavfi -i testsrc2=size=320x180:rate=30:duration=7 {Encode} \"{Path.Combine(root, "clip 10.mp4")}\"");
            // 5 s en negro y 3 s de imagen: el 25 % y el 50 % caen en negro.
            await Make($"-f lavfi -i color=c=black:size=320x180:rate=30:duration=5 -f lavfi -i testsrc2=size=320x180:rate=30:duration=3 " +
                $"-filter_complex \"[0][1]concat=n=2:v=1\" {Encode} \"{Path.Combine(root, "negro.mp4")}\"");
            File.Copy(Path.Combine(root, "clip 1.mp4"), Path.Combine(root, "sub", "dentro.mp4"));
            var now = DateTime.Now;
            File.SetLastWriteTime(Path.Combine(root, "negro.mp4"), now.AddHours(-4));
            File.SetLastWriteTime(Path.Combine(root, "clip 1.mp4"), now.AddHours(-3));
            File.SetLastWriteTime(Path.Combine(root, "clip 2.mp4"), now.AddHours(-2));
            File.SetLastWriteTime(Path.Combine(root, "clip 10.mp4"), now.AddHours(-1));
            Directory.SetLastWriteTime(Path.Combine(root, "sub"), now.AddHours(-5));
            // 4K: el de las muestras (o uno generado), enlazado varias veces con nombres de esta vez (si no, saldrían de la caché).
            var sample4k = Directory.EnumerateFiles(Path.GetDirectoryName(mainVideo)!).FirstOrDefault(f => Path.GetFileName(f).Contains("4k", StringComparison.OrdinalIgnoreCase));
            if (sample4k == null)
            {
                sample4k = Path.Combine(root4k, "4k.mp4");
                await Make($"-f lavfi -i testsrc2=size=3840x2160:rate=30:duration=20 -c:v libx264 -preset ultrafast -g 60 -pix_fmt yuv420p \"{sample4k}\"");
            }
            var stamp = DateTime.Now.ToString("HHmmss");
            for (var i = 1; i <= 6; i++)
            {
                var link = Path.Combine(root4k, $"4k {i} {stamp}{Path.GetExtension(sample4k)}");
                if (!CreateHardLink(link, sample4k, 0))
                    File.Copy(sample4k, link);
            }
            // Para el vistazo en 1080p: el vídeo principal con un nombre de esta vez.
            var link1080 = Path.Combine(root4k, $"1080p {stamp}{Path.GetExtension(mainVideo)}");
            if (!CreateHardLink(link1080, mainVideo, 0))
                File.Copy(mainVideo, link1080);
            // Keyframes muy separados: 100 s con uno cada 3000 frames (uno solo) y 8 s con uno solo, como los de un generador
            // de vídeo (con solo keyframes, los 10 frames del vistazo serían el mismo).
            await Make($"-f lavfi -i testsrc2=size=640x360:rate=30:duration=100 -c:v libx264 -preset ultrafast -g 3000 -keyint_min 3000 -sc_threshold 0 -pix_fmt yuv420p \"{Path.Combine(rootGop, $"largo {stamp}.mp4")}\"");
            await Make($"-f lavfi -i testsrc2=size=640x360:rate=30:duration=8 -c:v libx264 -preset ultrafast -g 1000 -keyint_min 1000 -sc_threshold 0 -pix_fmt yuv420p \"{Path.Combine(rootGop, $"corto {stamp}.mp4")}\"");
            // Difíciles: un MP4 grabado por trozos (su índice no tiene los keyframes) y, si están, los de las muestras con los
            // que falló el vistazo (enlazados con nombres de esta vez, para que no salgan de la caché).
            await Make($"-f lavfi -i testsrc2=size=640x360:rate=30:duration=120 -c:v libx264 -preset ultrafast -g 60 -pix_fmt yuv420p -movflags frag_keyframe+empty_moov \"{Path.Combine(rootHard, $"trozos {stamp}.mp4")}\"");
            var samples = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "samples"));
            if (!Directory.Exists(samples))
                samples = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mainVideo)!, ".."));
            foreach (var name in new[] { "MP3 Largo.mp4", "estanteria.mp4", "ejemplo pelicula - Gangs of New York.avi" })
                // Uno de solo lectura no: el enlace lo sería también y no se podría borrar sin tocar el original.
                if (File.Exists(Path.Combine(samples, name)) && !File.GetAttributes(Path.Combine(samples, name)).HasFlag(FileAttributes.ReadOnly))
                    CreateHardLink(Path.Combine(rootHard, $"{Path.GetFileNameWithoutExtension(name)} {stamp}{Path.GetExtension(name)}"), Path.Combine(samples, name), 0);
            // Una carpeta con muchos vídeos 4K (para ver que el vistazo va por delante de sus miniaturas).
            for (var i = 1; i <= 40; i++)
            {
                var link = Path.Combine(rootMany, $"m {i:00} {stamp}{Path.GetExtension(sample4k)}");
                if (!CreateHardLink(link, sample4k, 0))
                    File.Copy(sample4k, link);
            }
            Log($"vídeos de prueba en {clock.ElapsedMilliseconds} ms (4K: {Path.GetFileName(sample4k)})");

            // ---- Abrir: la carpeta del vídeo abierto, con él recuadrado ----
            ShowFolderStrip(false);
            await Task.Delay(300);
            OnFolderShortcut();
            Check(await Until(() => _folderItems.Count > 0 && !FolderReveal.Animating, 5000) && DataStore.SamePath(_folderPath!, Path.GetDirectoryName(mainVideo)!),
                $"Ctrl + E abre la carpeta del vídeo ({_folderPath})");
            Check(_folderItems.Any(i => i.IsCurrent && string.Equals(i.Path, mainVideo, StringComparison.OrdinalIgnoreCase)), "el vídeo abierto, recuadrado");
            Check(await Until(() => FolderList.IsKeyboardFocusWithin, 2000), "Ctrl + E le da el teclado a la tira");
            ReturnFocusToVideo();

            // ---- Orden ----
            SetFolderSort(FolderListing.SortDate, true);
            var made = _folderThumbs.Timings.Count;
            NavigateFolder(root);
            Check(await Until(() => DataStore.SamePath(_folderPath!, root) && _folderItems.Count == 5, 5000), $"la carpeta de prueba: {Names()}");
            Check(Names() == "sub | clip 10.mp4 | clip 2.mp4 | clip 1.mp4 | negro.mp4", "por fecha, los más recientes a la izquierda y la carpeta delante");
            SetFolderSort(FolderListing.SortName, false);
            await Until(() => _folderItems.Count == 5 && _folderItems[1].Name == "clip 1.mp4", 3000);
            Check(Names() == "sub | clip 1.mp4 | clip 2.mp4 | clip 10.mp4 | negro.mp4", $"por nombre, «clip 2» antes que «clip 10»: {Names()}");
            SetFolderSort(FolderListing.SortDate, true);
            await Until(() => _folderItems.Count == 5 && _folderItems[1].Name == "clip 10.mp4", 3000);

            // ---- Miniaturas: hechas, y la del vídeo que empieza en negro no es negra ----
            Check(await Until(() => _folderItems.Where(i => !i.IsFolder).All(i => i.Thumb != null), 20000), "las 4 miniaturas");
            foreach (var t in _folderThumbs.Timings.Skip(made))
                Log($"      {t.Name} ({t.Width} × {t.Height}): {t.Ms:0} ms");
            if (_folderItems.FirstOrDefault(i => i.Name == "negro.mp4")?.Thumb is BitmapSource black)
            {
                var stats = StatsOf(black);
                Check(stats.Mean > 40 && stats.Useful, $"la de «negro.mp4» no sale negra (luma media {stats.Mean:0}, desviación {stats.Deviation:0})");
            }
            else
                Check(false, "la de «negro.mp4» no está");
            SavePeekSnapshot(FolderStrip, "selftest-carpeta-tira.png");

            // ---- Entrar y subir ----
            ActivateFolderItem(_folderItems[0], keepKeyboard: false);
            Check(await Until(() => _folderPath != null && DataStore.SamePath(_folderPath, Path.Combine(root, "sub")), 3000) && _folderItems.Count == 1,
                $"clic en una carpeta entra en ella: {Names()}");
            FolderUp();
            Check(await Until(() => DataStore.SamePath(_folderPath!, root) && _folderItems.Count == 5, 3000), "↑ vuelve a la de arriba");

            // ---- La segunda vez, de la caché ----
            NavigateFolder(Path.Combine(root, "sub"));
            await Until(() => _folderPath!.EndsWith("sub", StringComparison.Ordinal), 3000);
            _folderThumbs.SetWanted([]);
            made = _folderThumbs.Timings.Count;
            clock.Restart();
            NavigateFolder(root);
            var cached = await Until(() => DataStore.SamePath(_folderPath!, root) && _folderItems.Count == 5
                && _folderItems.Where(i => !i.IsFolder).All(i => i.Thumb != null), 3000);
            Check(cached && clock.ElapsedMilliseconds < 500 && _folderThumbs.Timings.Count == made,
                $"la segunda vez, de la caché: {clock.ElapsedMilliseconds} ms, {_folderThumbs.Timings.Count - made} hechas de nuevo");

            // ---- Clic: abre y reproduce ----
            var clip2 = _folderItems.First(i => i.Name == "clip 2.mp4");
            ActivateFolderItem(clip2, keepKeyboard: false);
            await Until(() => _currentPath != null && Path.GetFileName(_currentPath) == "clip 2.mp4" && _duration > 0, 5000);
            await Task.Delay(1500);
            Check(Path.GetFileName(_currentPath) == "clip 2.mp4" && !_nav.Paused && _nav.CurrentTime > 0.3,
                $"clic en una tarjeta: abre «{Path.GetFileName(_currentPath)}» y reproduce ({_nav.CurrentTime:0.00} s)");
            Check(_folderItems.First(i => i.Name == "clip 2.mp4").IsCurrent && !FolderList.IsKeyboardFocusWithin,
                "queda recuadrado y el teclado vuelve al vídeo");

            // ---- Ctrl + Re Pág / Av Pág ----
            async Task<string?> Adjacent(int direction)
            {
                var before = _currentPath;
                OpenAdjacentVideo(direction);
                await Until(() => _currentPath != before, 2000);
                await Task.Delay(300);
                return Path.GetFileName(_currentPath);
            }
            Check(await Adjacent(1) == "clip 1.mp4", $"Ctrl + Av Pág: el de la derecha ({Path.GetFileName(_currentPath)})");
            Check(await Adjacent(-1) == "clip 2.mp4", $"Ctrl + Re Pág: el de la izquierda ({Path.GetFileName(_currentPath)})");
            Check(await Adjacent(-1) == "clip 10.mp4", $"Ctrl + Re Pág otra vez ({Path.GetFileName(_currentPath)})");
            ToastText.Text = "";
            Check(await Adjacent(-1) == "clip 10.mp4" && ToastText.Text == S.FolderNoMoreVideos,
                $"en el primero no da la vuelta y avisa («{ToastText.Text}»)");
            // También con la tira cerrada.
            ShowFolderStrip(false);
            Check(await Adjacent(1) == "clip 2.mp4", $"con la tira cerrada, Ctrl + Av Pág ({Path.GetFileName(_currentPath)})");
            ShowFolderStrip(true);
            Check(await Until(() => _folderItems.Count == 5 && _folderWatcher != null, 3000), "al volver a abrirla, la misma carpeta, vigilada");

            // ---- Buscador de la carpeta ----
            void SearchKey(Key key) =>
                FolderSearch.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(FolderSearch)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            FocusFolderList();
            await Until(() => FolderList.IsKeyboardFocusWithin, 2000);
            // Lo que hace Ctrl + F con el teclado en la tira (los modificadores salen del teclado de verdad).
            FocusFolderSearch();
            Check(FolderSearch.IsKeyboardFocused, "Ctrl + F con el teclado en la tira va a su buscador");
            FolderSearch.Text = "CLIP";
            Check(Names() == "clip 10.mp4 | clip 2.mp4 | clip 1.mp4", $"«CLIP» filtra al momento, sin mayúsculas: {Names()}");
            FolderSearch.Text = "négro";
            Check(Names() == "negro.mp4", $"sin tildes: {Names()}");
            FolderSearch.Text = "su";
            Check(Names() == "sub", $"también las carpetas: {Names()}");
            FolderSearch.Text = "zzz";
            Check(_folderItems.Count == 0 && FolderEmpty.Visibility == Visibility.Visible && FolderEmpty.Text == S.FolderNoMatches,
                $"sin coincidencias: «{FolderEmpty.Text}»");
            FolderSearch.Text = "clip";
            SearchKey(Key.Down);
            Check(FolderList.IsKeyboardFocusWithin && ReferenceEquals(FolderList.SelectedItem, _folderItems[0]), "↓ baja a las tarjetas");
            FocusFolderSearch();
            SearchKey(Key.Enter);
            Check(await Until(() => Path.GetFileName(_currentPath) == "clip 10.mp4", 3000) && !FolderStrip.IsKeyboardFocusWithin,
                $"Intro abre la primera ({Path.GetFileName(_currentPath)}) y el teclado vuelve al vídeo");
            await Task.Delay(300);
            FocusFolderSearch();
            SearchKey(Key.Escape);
            Check(FolderSearch.Text == "" && _folderItems.Count == 5 && FolderSearch.IsKeyboardFocused, "Esc vacía el cuadro");
            SearchKey(Key.Escape);
            Check(!FolderStrip.IsKeyboardFocusWithin, "Esc con el cuadro vacío devuelve el teclado al vídeo");
            FolderSearch.Text = "negro";
            Check(await Adjacent(1) == "clip 2.mp4", $"Ctrl + Av Pág no tiene en cuenta el filtro ({Path.GetFileName(_currentPath)})");
            NavigateFolder(Path.Combine(root, "sub"));
            Check(await Until(() => _folderPath!.EndsWith("sub", StringComparison.Ordinal) && _folderItems.Count == 1, 3000) && FolderSearch.Text == "",
                "al cambiar de carpeta, el buscador se vacía");
            NavigateFolder(root);
            await Until(() => DataStore.SamePath(_folderPath!, root) && _folderItems.Count == 5, 3000);

            // ---- Miniatura elegida a mano ----
            var card2 = _folderItems.First(i => i.Name == "clip 2.mp4");
            await Until(() => card2.Thumb != null, 5000);
            var autoThumb = card2.Thumb;
            _nav.Pause();
            _nav.SeekTo(0.5);
            await Task.Delay(1000);
            List<string> VideoMenuHeaders() => BuildVideoMenu()!.Items.OfType<MenuItem>().Select(i => i.Header as string ?? "").ToList();
            Check(VideoMenuHeaders().Contains(S.UseFrameAsVideoThumbnail) && !VideoMenuHeaders().Contains(S.ResetVideoThumbnail),
                "menú de la imagen: «Usar este frame como miniatura del vídeo»");
            Check(await UseFrameAsVideoThumbnail(), "usar el frame que se ve como miniatura");
            var fingerprint = _bookmarks!.Fingerprint;
            var manualKey = card2.ManualKey;
            var chosen = card2.Thumb;
            Check(manualKey != null && chosen != null && autoThumb != null && PixelDiff(chosen, autoThumb) > 2 && _current!.ThumbTime is { } thumbTime && Math.Abs(thumbTime - 0.5) < 0.1,
                $"la tarjeta la enseña al momento y la biblioteca la guarda (ThumbTime {_current?.ThumbTime}; diferencia con la automática {(chosen != null && autoThumb != null ? PixelDiff(chosen, autoThumb) : -1):0.0})");
            Check(VideoMenuHeaders().Contains(S.ResetVideoThumbnail), "con una elegida, «Volver a la miniatura automática» en el menú de la imagen");
            ShowFolderItemMenu(card2);
            await Task.Delay(400);
            var cardMenu = OpenContextMenus().FirstOrDefault();
            var cardHeaders = cardMenu?.Items.OfType<MenuItem>().Select(i => i.Header as string ?? "").ToList() ?? [];
            if (cardMenu != null)
                cardMenu.IsOpen = false;
            Check(cardHeaders.Contains(S.ResetVideoThumbnail), $"y en el de la tarjeta ({string.Join(" | ", cardHeaders)})");
            NavigateFolder(Path.Combine(root, "sub"));
            await Until(() => _folderPath!.EndsWith("sub", StringComparison.Ordinal), 3000);
            NavigateFolder(root);
            Check(await Until(() => _folderItems.FirstOrDefault(i => i.Name == "clip 2.mp4") is { ManualKey: not null, Thumb: { } again } && PixelDiff(again, chosen!) < 3, 5000),
                "al volver a la carpeta, la elegida (leída de disco)");
            // Renombrado: al abrirlo, la biblioteca lo reconoce por su huella y la tarjeta enseña la elegida.
            OpenByHand(Path.Combine(root, "clip 1.mp4"));
            await Until(() => Path.GetFileName(_currentPath) == "clip 1.mp4" && _duration > 0, 5000);
            await Task.Delay(500);
            var renamed = Path.Combine(root, "clip 2b.mp4");
            for (var i = 0; ; i++)
                try
                {
                    File.Move(Path.Combine(root, "clip 2.mp4"), renamed);
                    break;
                }
                catch (IOException) when (i < 30)
                {
                    await Task.Delay(100);
                }
            await Until(() => _folderItems.Any(i => i.Name == "clip 2b.mp4"), 5000);
            OpenByHand(renamed);
            await Until(() => Path.GetFileName(_currentPath) == "clip 2b.mp4" && _duration > 0, 5000);
            Check(await Until(() => _folderItems.FirstOrDefault(i => i.Name == "clip 2b.mp4") is { ManualKey: not null, Thumb: { } kept } && PixelDiff(kept, chosen!) < 3, 5000),
                "renombrado, sigue con la elegida");
            ResetVideoThumbnail(fingerprint);
            Check(await Until(() => _folderItems.FirstOrDefault(i => i.Name == "clip 2b.mp4") is { ManualKey: null, Thumb: { } auto } && PixelDiff(auto, autoThumb!) < 3, 8000)
                    && _current?.ThumbTime == null && !File.Exists(_folderThumbs.JpegOf(manualKey!)),
                "«Volver a la miniatura automática»: vuelve la de antes y la elegida se borra");

            // ---- Unidades y carpetas recientes ----
            NavigateFolder(Path.Combine(root, "sub"));
            await Until(() => _folderPath!.EndsWith("sub", StringComparison.Ordinal), 3000);
            NavigateFolder(root);
            await Until(() => DataStore.SamePath(_folderPath!, root), 3000);
            var missing = root + "-ya-no-esta";
            s.FolderRecent.Insert(1, missing);
            clock.Restart();
            var places = await FolderPlacesAsync();
            Log($"      desplegable de la ruta en {clock.ElapsedMilliseconds} ms: {string.Join(" | ", places.Drives.Select(d => d.Name))}");
            Check(places.Recent.FirstOrDefault() is { } latest && DataStore.SamePath(latest, Path.Combine(root, "sub")) && !places.Recent.Any(r => DataStore.SamePath(r, root)),
                $"recientes: la última arriba, sin la de ahora ({string.Join(" | ", places.Recent.Take(3))})");
            Check(!s.FolderRecent.Contains(missing) && !places.Recent.Contains(missing), "una reciente que ya no existe se quita");
            // Quitar una a mano: con su × y con Supr; y borrarlas todas.
            var extra = new[] { root4k, rootGop };
            foreach (var folder in extra)
                if (!s.FolderRecent.Any(f => DataStore.SamePath(f, folder)))
                    s.FolderRecent.Add(folder);
            OnFolderPlacesClick(FolderPlacesButton, new RoutedEventArgs());
            ContextMenu? placesMenu = null;
            await Until(() => (placesMenu = OpenContextMenus().FirstOrDefault()) != null && placesMenu.Items.OfType<MenuItem>().Any(i => i.Tag is string), 3000);
            List<MenuItem> RecentItems() => placesMenu?.Items.OfType<MenuItem>().Where(i => i.Tag is string).ToList() ?? [];
            var recentBefore = RecentItems().Select(i => (string)i.Tag).ToList();
            var first = RecentItems().FirstOrDefault();
            var cross = first?.Header is DockPanel panel ? panel.Children.OfType<Button>().FirstOrDefault() : null;
            if (first != null)
                first.Focus();
            await Task.Delay(150);
            Check(cross != null && cross.Visibility == Visibility.Visible && placesMenu!.Items.OfType<MenuItem>().Any(i => i.Header as string == S.FolderRecentClear),
                $"desplegable: cada reciente con su × al resaltarla, y «{S.FolderRecentClear}» ({recentBefore.Count} recientes)");
            await Task.Delay(200);
            SaveElementSnapshot(placesMenu!, Path.Combine(_store.Folder, "selftest-carpeta-recientes.png"));
            cross?.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            await Task.Delay(100);
            var crossed = recentBefore.FirstOrDefault();
            Check(crossed != null && !s.FolderRecent.Any(f => DataStore.SamePath(f, crossed)) && !RecentItems().Any(i => (string)i.Tag == crossed) && placesMenu!.IsOpen
                    && !DataStore.SamePath(_folderPath!, crossed),
                $"la × la quita de la lista y del menú, sin abrirla ni cerrar el menú ({RecentItems().Count} quedan)");
            var second = RecentItems().FirstOrDefault();
            second?.Focus();
            placesMenu?.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(placesMenu)!, 0, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await Task.Delay(100);
            Check(second != null && !s.FolderRecent.Any(f => DataStore.SamePath(f, (string)second.Tag)) && !RecentItems().Contains(second),
                $"Supr quita la resaltada ({RecentItems().Count} quedan)");
            var clearItem = placesMenu?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == S.FolderRecentClear);
            clearItem?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (placesMenu != null)
                placesMenu.IsOpen = false;
            places = await FolderPlacesAsync();
            Check(s.FolderRecent.Count == 0 && places.Recent.Count == 0, $"«{S.FolderRecentClear}» las quita todas");
            var drive = Path.GetPathRoot(root)!;
            Check(places.Drives.Any(d => string.Equals(d.Path, drive, StringComparison.OrdinalIgnoreCase) && d.Name.Contains(drive.TrimEnd('\\'))),
                $"las unidades, con nombre y letra ({drive})");
            NavigateFolder(drive);
            await Until(() => _folderPath != null && !FolderShowsDrives && DataStore.SamePath(_folderPath, drive), 5000);
            FolderUp();
            Check(await Until(() => FolderShowsDrives && _folderItems.Any(i => i.IsDrive && string.Equals(i.Path, drive, StringComparison.OrdinalIgnoreCase)), 5000)
                    && !FolderUpButton.IsEnabled,
                $"subir desde la raíz enseña las unidades: {Names()}");
            SavePeekSnapshot(FolderStrip, "selftest-carpeta-unidades.png");
            ActivateFolderItem(_folderItems.First(i => i.IsDrive && string.Equals(i.Path, drive, StringComparison.OrdinalIgnoreCase)), keepKeyboard: false);
            Check(await Until(() => !FolderShowsDrives && _folderPath != null && DataStore.SamePath(_folderPath, drive), 5000), "y un clic entra en una");
            NavigateFolder(root);
            await Until(() => DataStore.SamePath(_folderPath!, root) && _folderItems.Count == 5, 3000);

            // ---- Un archivo nuevo aparece solo (y uno borrado desaparece) ----
            var listings = _folderListings;
            File.Copy(Path.Combine(root, "clip 1.mp4"), Path.Combine(root, "nuevo.mp4"));
            File.SetLastWriteTime(Path.Combine(root, "nuevo.mp4"), DateTime.Now);
            Check(await Until(() => _folderItems.Any(i => i.Name == "nuevo.mp4"), 5000), $"un archivo nuevo aparece solo ({Names()})");
            Check(_folderItems.ElementAtOrDefault(1)?.Name == "nuevo.mp4", "y, el más reciente, a la izquierda");
            // Si justo se está haciendo su miniatura, está abierto un momento.
            for (var i = 0; ; i++)
                try
                {
                    File.Delete(Path.Combine(root, "nuevo.mp4"));
                    break;
                }
                catch (IOException) when (i < 20)
                {
                    await Task.Delay(100);
                }
            Check(await Until(() => !_folderItems.Any(i => i.Name == "nuevo.mp4"), 5000), "uno borrado desaparece");
            Log($"      la lista se rehízo {_folderListings - listings} veces");

            // ---- 4K: la reproducción no pierde frames mientras se hacen las miniaturas ----
            Open(mainVideo);
            await Until(() => _currentPath == mainVideo && _duration > 0, 5000);
            await Task.Delay(2500);
            // Desde el principio (si no, sigue donde se dejó y puede acabarse antes de medir).
            _nav.SeekTo(0);
            await Task.Delay(300);
            if (_nav.Paused)
                _nav.TogglePlay();
            await Task.Delay(1000);
            var dropped = _player.DroppedFrames;
            await Task.Delay(6000);
            var baseline = _player.DroppedFrames - dropped;
            Log($"      sin miniaturas: {baseline} frames perdidos en 6 s");
            made = _folderThumbs.Timings.Count;
            dropped = _player.DroppedFrames;
            clock.Restart();
            NavigateFolder(root4k);
            var done = await Until(() => _folderThumbs.Timings.Count - made >= 6 || clock.ElapsedMilliseconds > 60000 && !_folderThumbs.Busy, 90000);
            var seconds = clock.Elapsed.TotalSeconds;
            var lost = _player.DroppedFrames - dropped;
            Check(done && _folderThumbs.Timings.Count - made >= 6, $"6 miniaturas 4K en {seconds:0.0} s");
            foreach (var t in _folderThumbs.Timings.Skip(made))
                Log($"      {t.Name} ({t.Width} × {t.Height}): {t.Ms:0} ms");
            Check(!_nav.Paused && lost <= Math.Max(2, baseline * seconds / 6 * 2),
                $"reproduciendo mientras tanto: {lost} frames perdidos en {seconds:0.0} s (sin miniaturas, {baseline} en 6 s)");
            await Task.Delay(500);
            SavePeekSnapshot(FolderStrip, "selftest-carpeta-4k.png");

            // ---- Vistazo de las tarjetas: 4K reproduciendo y 1080p ----
            // "placed": cada frame entre el punto anterior y el suyo (en 4K con keyframes cada 10 s, decodificar hasta el
            // punto pasa del límite por frame: ahí solo distintos y en orden).
            async Task PeekCard(FolderItem card, string label, bool placed = true)
            {
                var key = card.Key!;
                var order = new List<int>();
                void Track(string k, int i, ImageSource _, double __)
                {
                    if (k == key)
                        order.Add(i);
                }
                _folderThumbs.PeekFrame += Track;
                var before = _folderThumbs.PeekTimings.Count;
                var peekClock = Stopwatch.StartNew();
                PeekFolderItem(card, 6);
                var first = await Until(() => card.PeekImage != null, 10000) ? peekClock.ElapsedMilliseconds : -1;
                var whole = await Until(() => _folderThumbs.PeekTimings.Count > before, 30000);
                _folderThumbs.PeekFrame -= Track;
                var ms = whole ? _folderThumbs.PeekTimings[^1].Ms : -1;
                Check(whole && _peekFrames.TryGetValue(key, out var all) && all.All(f => f != null), $"vistazo {label}: el primer frame en {first} ms, los 10 en {ms:0} ms");
                Check(order.FirstOrDefault(-1) == 6, $"vistazo {label}: empieza por el del ratón ({string.Join(", ", order)})");
                // Los 10, distintos, en orden y cada uno cerca de su punto (entre el anterior y el suyo).
                if (_peekFrames.TryGetValue(key, out var shots) && _peekTimes.TryGetValue(key, out var times) && card.Info is { Duration: > 0 } info)
                {
                    var gap = info.Duration * 0.9 / (FolderThumbnails.PeekFrames - 1);
                    var near = Enumerable.Range(0, FolderThumbnails.PeekFrames).All(i =>
                        times[i] <= info.Duration * FolderThumbnails.PeekAt(i) + 0.05 && times[i] >= info.Duration * FolderThumbnails.PeekAt(i) - gap * 0.75 - 0.05);
                    var ordered = Enumerable.Range(1, FolderThumbnails.PeekFrames - 1).All(i => times[i] > times[i - 1]);
                    var diffs = Enumerable.Range(1, FolderThumbnails.PeekFrames - 1).Select(i => shots[i] != null && shots[i - 1] != null ? PixelDiff(shots[i]!, shots[i - 1]!) : 0).ToList();
                    Check((near || !placed) && ordered && diffs.All(d => d > 0.5),
                        $"vistazo {label}: 10 frames distintos, en orden{(placed ? " y en su sitio" : "")} ({string.Join(" ", times.Select(t => t.ToString("0.0")))} s; puntos {string.Join(" ", Enumerable.Range(0, FolderThumbnails.PeekFrames).Select(i => (info.Duration * FolderThumbnails.PeekAt(i)).ToString("0.0")))}; diferencias {string.Join(" ", diffs.Select(d => d.ToString("0.0")))})");
                }
                else
                    Check(false, $"vistazo {label}: sin los instantes de los frames");
                PeekFolderItem(card, 0);
                var f0 = card.PeekImage;
                PeekFolderItem(card, 9);
                var f9 = card.PeekImage;
                await Task.Delay(100);
                SavePeekSnapshot(FolderStrip, $"selftest-carpeta-vistazo-{label}.png");
                Check(card.PeekIndex == 9 && card.PeekVisibility == Visibility.Visible && f0 != null && f9 != null && PixelDiff(f0, f9) > 2,
                    $"vistazo {label}: otro frame según la posición, con la marca ({(f0 != null && f9 != null ? PixelDiff(f0, f9) : -1):0.0})");
                var segments = card.PeekSegments;
                Check(segments.Count == FolderThumbnails.PeekFrames && segments.Distinct().Count() == 2 && card.PeekTime.Length > 0 && card.PeekTimeVisibility == Visibility.Visible,
                    $"vistazo {label}: los 10 segmentos llenos, el del ratón en azul, y el instante en la esquina ({card.PeekTime})");
                EndFolderPeek();
                Check(card.PeekImage == null && ReferenceEquals(card.DisplayThumb, card.Thumb) && card.PeekVisibility == Visibility.Collapsed,
                    $"vistazo {label}: al salir, la miniatura de siempre");
                // Olvidado de memoria: se lee del disco.
                _peekFrames.Remove(key);
                _peekOrder.Remove(key);
                peekClock.Restart();
                PeekFolderItem(card, 3);
                var cachedPeek = await Until(() => _peekFrames.TryGetValue(key, out var again) && again.All(f => f != null), 3000);
                Check(cachedPeek && _folderThumbs.PeekTimings.Count == before + 1, $"vistazo {label}: la segunda vez, de la caché en {peekClock.ElapsedMilliseconds} ms");
                EndFolderPeek();
            }
            dropped = _player.DroppedFrames;
            clock.Restart();
            await PeekCard(_folderItems.First(i => i.Name.StartsWith("4k 1", StringComparison.Ordinal)), "4K", placed: false);
            lost = _player.DroppedFrames - dropped;
            seconds = clock.Elapsed.TotalSeconds;
            Check(!_nav.Paused && lost <= Math.Max(2, baseline * seconds / 6 * 2),
                $"reproduciendo mientras se hace el vistazo 4K: {lost} frames perdidos en {seconds:0.0} s");
            await PeekCard(_folderItems.First(i => i.Name.StartsWith("1080p", StringComparison.Ordinal)), "1080p");

            // ---- Vistazo con keyframes muy separados ----
            NavigateFolder(rootGop);
            Check(await Until(() => DataStore.SamePath(_folderPath!, rootGop) && _folderItems.Count == 2 && _folderItems.All(i => i.Info != null), 20000),
                $"carpeta con keyframes muy separados: {Names()}");
            await PeekCard(_folderItems.First(i => i.Name.StartsWith("largo", StringComparison.Ordinal)), "keyframe cada 100 s");
            await PeekCard(_folderItems.First(i => i.Name.StartsWith("corto", StringComparison.Ordinal)), "8 s con un keyframe");

            // ---- Vistazo interrumpido: el ratón pasa a otra tarjeta a medias, y aun así acaba ----
            NavigateFolder(rootHard);
            Check(await Until(() => DataStore.SamePath(_folderPath!, rootHard) && _folderItems.Count > 0 && _folderItems.All(i => i.Info != null), 60000),
                $"vídeos difíciles: {Names()}");
            var hardCards = _folderItems.Where(i => i.Key != null).ToList();
            var logFrom = _folderThumbs.PeekLog.Count;
            var sweep = Stopwatch.StartNew();
            // Pasa por todas, sin esperar a que acaben (como al cruzar la tira con el ratón), y sale.
            foreach (var card in hardCards)
            {
                PeekFolderItem(card, 4);
                await Until(() => card.PeekImage != null, 3000);
            }
            EndFolderPeek();
            var allDone = await Until(() => hardCards.All(c => _folderThumbs.HasPeek(c.Key!)), 60000);
            Check(allDone, $"los vistazos dejados a medias se acaban solos, sin el ratón ({hardCards.Count(c => _folderThumbs.HasPeek(c.Key!))} de {hardCards.Count} en {sweep.Elapsed.TotalSeconds:0.0} s)");
            foreach (var line in _folderThumbs.PeekLog.Skip(logFrom))
                Log($"      {line}");
            foreach (var card in hardCards)
            {
                // Al volver: los 10, sin huecos, distintos y en orden.
                PeekFolderItem(card, 5);
                var complete = await Until(() => _peekFrames.TryGetValue(card.Key!, out var f) && f.All(x => x != null), 5000);
                var times = _peekTimes.GetValueOrDefault(card.Key!) ?? [];
                var shots = _peekFrames.GetValueOrDefault(card.Key!) ?? [];
                var ordered = complete && Enumerable.Range(1, FolderThumbnails.PeekFrames - 1).All(i => times[i] > times[i - 1]);
                var distinct = complete && Enumerable.Range(1, FolderThumbnails.PeekFrames - 1).All(i => PixelDiff(shots[i]!, shots[i - 1]!) > 0.5);
                Check(complete && ordered && distinct && card.PeekSegments.Distinct().Count() == 2,
                    $"{card.Name}: al volver, los 10 frames, distintos y en orden ({string.Join(" ", times.Select(t => TimeFormat.Format(t, withMilliseconds: false)))})");
                EndFolderPeek();
            }

            // ---- Con muchos vídeos, el vistazo va por delante de sus miniaturas ----
            var preempted = _folderThumbs.Preemptions;
            made = _folderThumbs.Timings.Count;
            NavigateFolder(rootMany);
            await Until(() => DataStore.SamePath(_folderPath!, rootMany) && _folderItems.Count == 40, 5000);
            await Until(() => _folderThumbs.Timings.Count > made, 10000);
            if (_folderItems.FirstOrDefault(i => i.Thumb == null && i.Key != null) is { } waiting)
            {
                var hoverClock = Stopwatch.StartNew();
                PeekFolderItem(waiting, 4);
                var firstFrame = await Until(() => waiting.PeekImage != null, 10000) ? hoverClock.ElapsedMilliseconds : -1;
                var allTen = await Until(() => _peekFrames.TryGetValue(waiting.Key!, out var f) && f.All(x => x != null), 20000) ? hoverClock.ElapsedMilliseconds : -1;
                Check(firstFrame is >= 0 and < 1500 && allTen >= 0,
                    $"con {_folderItems.Count} vídeos 4K haciéndose ({_folderThumbs.Timings.Count - made} hechos), el vistazo va primero: el primer frame en {firstFrame} ms, los 10 en {allTen} ms ({_folderThumbs.Preemptions - preempted} miniatura dejada para después)");
                EndFolderPeek();
                var resumed = _folderThumbs.Timings.Count;
                Check(await Until(() => _folderThumbs.Timings.Count > resumed, 10000), "y luego siguen las miniaturas");
            }
            else
                Check(false, "con muchos vídeos: no quedó ninguna tarjeta sin miniatura para probar");
        }
        catch (Exception e)
        {
            Check(false, $"excepción: {e}");
        }
        finally
        {
            try
            {
                await CleanUp();
            }
            catch (Exception e)
            {
                Check(false, $"excepción al terminar: {e}");
            }
            Log(failures == 0 ? "TODO BIEN" : $"{failures} FALLOS");
            File.WriteAllLines(Path.Combine(_store.Folder, "selftest.log"), lines);
            Close();
        }

        async Task CleanUp()
        {
            ShowFolderStrip(false);
            (s.FolderStripOpen, s.FolderSort, s.FolderSortDescending, s.FolderLast, s.FolderThumbHeight) = saved;
            s.FolderRecent = savedRecent;
            _store.SaveSettings();
            if (_currentPath != null && !string.Equals(Path.GetFullPath(_currentPath), mainVideo, StringComparison.OrdinalIgnoreCase))
                Open(mainVideo);
            await Task.Delay(1500);
            try
            {
                foreach (var folder in new[] { root, root4k, rootGop, rootMany, rootHard })
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log($"      no se pudo borrar la carpeta de prueba: {e.Message}");
            }
        }
    }

    private static FolderThumbnails.FrameStats StatsOf(BitmapSource image)
    {
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var (width, height) = (bgra.PixelWidth, bgra.PixelHeight);
        var pixels = new byte[width * height * 4];
        bgra.CopyPixels(pixels, width * 4, 0);
        return FolderThumbnails.FrameStats.Of(pixels, width, height);
    }

    // Diferencia media de luma entre dos imágenes del mismo tamaño (0–255; de otro tamaño, 255).
    private static double PixelDiff(ImageSource a, ImageSource b)
    {
        static (byte[] Pixels, int Width, int Height) Bgra(BitmapSource source)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
            converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
            return (pixels, converted.PixelWidth, converted.PixelHeight);
        }
        if (a is not BitmapSource x || b is not BitmapSource y)
            return 255;
        var (pa, wa, ha) = Bgra(x);
        var (pb, wb, hb) = Bgra(y);
        if (wa != wb || ha != hb)
            return 255;
        double sum = 0;
        for (var i = 0; i < pa.Length; i += 4)
            sum += Math.Abs(0.114 * (pa[i] - pb[i]) + 0.587 * (pa[i + 1] - pb[i + 1]) + 0.299 * (pa[i + 2] - pb[i + 2]));
        return sum / (pa.Length / 4);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, nint security);
}
