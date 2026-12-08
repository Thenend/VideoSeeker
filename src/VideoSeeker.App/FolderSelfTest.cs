using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VideoSeeker.App.Data;

namespace VideoSeeker.App;

/// <summary>
/// Prueba automática del explorador de carpetas (VIDEOSEEKER_SELFTEST=carpeta): en una carpeta temporal dentro de los
/// datos de prueba, con vídeos generados con ffmpeg y fechas puestas a mano, comprueba el orden (fecha, nombre), entrar
/// y subir, que la miniatura de un vídeo que empieza en negro no sale negra, que la segunda vez salen de la caché al
/// momento, que un clic abre y reproduce, Ctrl + Re Pág / Av Pág, que un archivo nuevo aparece solo y que la
/// reproducción no pierde frames mientras se hacen miniaturas de vídeos 4K (y cuánto tarda cada una). Guarda
/// selftest-carpeta-*.png, borra la carpeta temporal y cierra.
/// </summary>
public partial class MainWindow
{
    public static bool FolderSelfTestEnabled => Environment.GetEnvironmentVariable("VIDEOSEEKER_SELFTEST") == "carpeta";

    private async Task RunFolderSelfTest()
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
        var root = Path.Combine(_store.Folder, "selftest-carpeta");
        var root4k = root + "-4k";
        try
        {
            await Task.Delay(1000);
            // ---- Los vídeos de prueba ----
            foreach (var folder in new[] { root, root4k })
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            Directory.CreateDirectory(root4k);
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
        }
        catch (Exception e)
        {
            Check(false, $"excepción: {e}");
        }
        finally
        {
            ShowFolderStrip(false);
            (s.FolderStripOpen, s.FolderSort, s.FolderSortDescending, s.FolderLast, s.FolderThumbHeight) = saved;
            _store.SaveSettings();
            if (_currentPath != null && !string.Equals(Path.GetFullPath(_currentPath), mainVideo, StringComparison.OrdinalIgnoreCase))
                Open(mainVideo);
            await Task.Delay(1500);
            try
            {
                Directory.Delete(root, recursive: true);
                Directory.Delete(root4k, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log($"      no se pudo borrar la carpeta de prueba: {e.Message}");
            }
            Log(failures == 0 ? "TODO BIEN" : $"{failures} FALLOS");
            File.WriteAllLines(Path.Combine(_store.Folder, "selftest.log"), lines);
            Close();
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, nint security);
}
