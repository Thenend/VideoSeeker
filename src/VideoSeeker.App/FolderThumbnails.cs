using System.Diagnostics;
using System.IO;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VideoSeeker.App.Data;
using VideoSeeker.Inspect;

namespace VideoSeeker.App;

/// <summary>Lo que se sabe de un vídeo del explorador de carpetas al hacer su miniatura (índice de la caché).</summary>
public sealed class FolderThumbInfo
{
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    /// <summary>Última vez que salió en el explorador: las que llevan 6 meses sin verse se borran.</summary>
    public DateTime Seen { get; set; }
    /// <summary>No se pudo leer (sale con el icono de película; con otro tamaño o fecha, es otra clave y se reintenta).</summary>
    public bool Failed { get; set; }
}

public sealed class FolderThumbIndex
{
    public Dictionary<string, FolderThumbInfo> Videos { get; set; } = [];
}

/// <summary>
/// Miniaturas del explorador de carpetas: un frame representativo de cada vídeo (el de más detalle de tres candidatos,
/// solo keyframes), en JPEG de 320 px en data\cache\videothumbs\&lt;clave&gt;.jpg, con un índice (duración, resolución,
/// fps). La clave sale del nombre, el tamaño y la fecha del archivo, sin leerlo: un vídeo que cambia se regenera y uno
/// movido de carpeta conserva la suya.
/// Se hacen de una en una en un hilo propio en el modo de segundo plano de Windows (CPU y disco con la prioridad más
/// baja), con 2 hilos de decodificación, en el orden que pida la tira (<see cref="SetWanted"/>): lo visible primero.
/// </summary>
public sealed class FolderThumbnails : IDisposable
{
    public const int Width = 320;
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(183);
    // Un archivo escrito hace menos de esto puede estar grabándose: se espera a que deje de crecer.
    private static readonly TimeSpan StillWriting = TimeSpan.FromSeconds(5);

    private readonly string _folder;
    private readonly string _indexFile;
    private readonly Task _ffmpegReady;
    private readonly Dispatcher _dispatcher;
    private readonly Lock _gate = new();
    private readonly FolderThumbIndex _index;
    private bool _indexDirty;
    private readonly DispatcherTimer _saveTimer;
    private List<(string Key, string Path)> _wanted = [];
    private readonly HashSet<string> _working = [];
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _stop = new();
    private CancellationTokenSource? _current;
    private string? _currentKey;
    private Thread? _worker;
    // Grabándose: la clave y cuándo volver a mirarlo.
    private readonly Dictionary<string, DateTime> _deferred = [];

    /// <summary>Una miniatura nueva (en el hilo de la interfaz): su clave, lo sabido del vídeo y la imagen (null si no se pudo).</summary>
    public event Action<string, FolderThumbInfo, ImageSource?>? Ready;

    /// <summary>Para la autoprueba: lo que tardó cada una (ms) y de qué tamaño era el vídeo.</summary>
    public List<(double Ms, int Width, int Height, string Name)> Timings { get; } = [];
    /// <summary>Para la autoprueba: si está haciendo una ahora mismo.</summary>
    public bool Busy { get { lock (_gate) return _currentKey != null; } }

    public FolderThumbnails(string dataFolder, Task ffmpegReady, Dispatcher dispatcher)
    {
        _folder = Path.Combine(dataFolder, "cache", "videothumbs");
        _indexFile = Path.Combine(_folder, "index.json");
        _ffmpegReady = ffmpegReady;
        _dispatcher = dispatcher;
        _index = DataStore.LoadFile<FolderThumbIndex>(_indexFile) ?? new FolderThumbIndex();
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(3) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveIndex();
        };
        // Al arrancar, en segundo plano: fuera las de vídeos que llevan 6 meses sin verse.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20), _stop.Token);
            CleanUp();
        });
    }

    /// <summary>La clave de un archivo: nombre (sin carpeta), tamaño y fecha de modificación.</summary>
    public static string KeyOf(string path, long size, DateTime modifiedUtc)
    {
        var text = $"{Path.GetFileName(path).ToLowerInvariant()}|{size}|{modifiedUtc.Ticks}";
        return Convert.ToHexString(XxHash64.Hash(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public string JpegOf(string key) => Path.Combine(_folder, key + ".jpg");

    /// <summary>Lo sabido de un vídeo si ya tiene miniatura (o se sabe que no se puede leer); null si aún no.</summary>
    public FolderThumbInfo? InfoOf(string key)
    {
        lock (_gate)
            return _index.Videos.TryGetValue(key, out var info) ? info : null;
    }

    /// <summary>Ha salido en la tira (para no borrarla en la limpieza).</summary>
    public void Seen(string key)
    {
        lock (_gate)
        {
            if (!_index.Videos.TryGetValue(key, out var info) || DateTime.UtcNow - info.Seen < TimeSpan.FromDays(1))
                return;
            info.Seen = DateTime.UtcNow;
            _indexDirty = true;
        }
        _saveTimer.Start();
    }

    /// <summary>Lee de disco la miniatura guardada (fuera del hilo de la interfaz); null si no está.</summary>
    public Task<ImageSource?> LoadAsync(string key) => Task.Run(() => LoadJpeg(JpegOf(key)));

    /// <summary>
    /// Las que faltan, en el orden en que hacerlas (lo visible primero, luego una pantalla a cada lado). Sustituye a la
    /// lista anterior: si la que se está haciendo ya no está, se cancela (cambiar de carpeta). Vacía, para.
    /// </summary>
    public void SetWanted(IReadOnlyList<(string Key, string Path)> wanted)
    {
        lock (_gate)
        {
            _wanted = [.. wanted.Where(w => !_index.Videos.ContainsKey(w.Key))];
            if (_currentKey != null && !_wanted.Any(w => w.Key == _currentKey))
                _current?.Cancel();
        }
        if (wanted.Count > 0 && _worker == null)
        {
            _worker = new Thread(Work) { IsBackground = true, Name = "Miniaturas de carpeta" };
            _worker.Start();
        }
        _signal.Set();
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool SetThreadPriority(nint thread, int priority);

    private const int ThreadModeBackgroundBegin = 0x00010000;

    private void Work()
    {
        // CPU y disco con la prioridad más baja de Windows: con discos duros o unidades de red, leer vídeos para las
        // miniaturas no le quita lectura a la reproducción.
        SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin);
        try
        {
            _ffmpegReady.Wait(_stop.Token);
        }
        catch (Exception)
        {
            return;
        }
        var handles = new[] { _signal, _stop.Token.WaitHandle };
        while (!_stop.IsCancellationRequested)
        {
            (string Key, string Path)? next = null;
            CancellationTokenSource? cts = null;
            TimeSpan? retry = null;
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                foreach (var w in _wanted)
                {
                    if (_index.Videos.ContainsKey(w.Key))
                        continue;
                    if (_deferred.TryGetValue(w.Key, out var at) && at > now)
                    {
                        retry = retry is { } r && r < at - now ? r : at - now;
                        continue;
                    }
                    next = w;
                    break;
                }
                if (next is { } n)
                {
                    _wanted.RemoveAll(w => w.Key == n.Key);
                    _currentKey = n.Key;
                    cts = _current = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                }
            }
            if (next is not { } item || cts == null)
            {
                WaitHandle.WaitAny(handles, retry ?? Timeout.InfiniteTimeSpan);
                continue;
            }
            try
            {
                Make(item.Key, item.Path, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_gate)
                    _currentKey = null;
                cts.Dispose();
            }
        }
    }

    private void Make(string key, string path, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        DateTime written;
        try
        {
            written = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (DateTime.UtcNow - written < StillWriting)
        {
            Defer(key, path);
            return;
        }
        FolderThumbInfo info;
        (byte[] Pixels, int Width, int Height)? image = null;
        try
        {
            using var decoder = new Thumbnailer(path, threads: 2);
            info = new FolderThumbInfo
            {
                Duration = decoder.Duration, Width = decoder.VideoWidth, Height = decoder.VideoHeight, Fps = decoder.FrameRate,
                Seen = DateTime.UtcNow,
            };
            image = Choose(decoder, token);
        }
        catch (Exception e) when (e is FFmpegException or IOException or UnauthorizedAccessException)
        {
            // Un MP4 que aún se está grabando no se puede abrir: se reintenta al rato, cuando deje de crecer.
            if (DateTime.UtcNow - written < TimeSpan.FromMinutes(2))
            {
                Defer(key, path);
                return;
            }
            info = new FolderThumbInfo { Seen = DateTime.UtcNow };
        }
        token.ThrowIfCancellationRequested();
        ImageSource? bitmap = null;
        if (image is { } grabbed)
        {
            try
            {
                bitmap = SaveJpeg(key, grabbed.Pixels, grabbed.Width, grabbed.Height);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        info.Failed = bitmap == null;
        lock (_gate)
        {
            _index.Videos[key] = info;
            _indexDirty = true;
            _deferred.Remove(key);
            Timings.Add((clock.Elapsed.TotalMilliseconds, info.Width, info.Height, Path.GetFileName(path)));
        }
        _dispatcher.BeginInvoke(() =>
        {
            _saveTimer.Start();
            Ready?.Invoke(key, info, bitmap);
        });
    }

    private void Defer(string key, string path)
    {
        lock (_gate)
        {
            _deferred[key] = DateTime.UtcNow + StillWriting;
            if (!_wanted.Any(w => w.Key == key))
                _wanted.Add((key, path));
        }
    }

    // ---- Elegir el frame ----

    private const double MinMean = 24, MaxMean = 232, MinDeviation = 12;

    /// <summary>
    /// El frame con más detalle de los keyframes al 25, 50 y 75 % del vídeo, sin los casi negros, casi blancos o casi
    /// planos; si no vale ninguno, el 10 % y el 90 %; si tampoco, el menos plano. En vídeos de menos de 2 s, el del medio.
    /// </summary>
    private static (byte[] Pixels, int Width, int Height)? Choose(Thumbnailer decoder, CancellationToken token)
    {
        var duration = decoder.Duration;
        if (duration < 2)
            return decoder.Grab(Math.Max(0, duration / 2), Width, token);
        var tried = new List<((byte[] Pixels, int Width, int Height) Image, FrameStats Stats)>();
        foreach (var round in new[] { new[] { 0.25, 0.5, 0.75 }, new[] { 0.1, 0.9 } })
        {
            foreach (var at in round)
            {
                token.ThrowIfCancellationRequested();
                // Solo el keyframe de antes (un frame); si el contenedor no los marca, el frame de ese instante.
                var image = decoder.GrabKeyframe(duration * at, Width, token) ?? decoder.Grab(duration * at, Width, token);
                if (image is { } found)
                    tried.Add((found, FrameStats.Of(found.Pixels, found.Width, found.Height)));
            }
            var good = tried.Where(t => t.Stats.Useful).ToList();
            if (good.Count > 0)
                return good.MaxBy(t => t.Stats.Detail).Image;
        }
        return tried.Count > 0 ? tried.MaxBy(t => t.Stats.Deviation).Image : null;
    }

    /// <summary>Luma media, su desviación y cuánto detalle hay (diferencia media entre píxeles vecinos).</summary>
    public readonly record struct FrameStats(double Mean, double Deviation, double Detail)
    {
        public bool Useful => Mean >= MinMean && Mean <= MaxMean && Deviation >= MinDeviation;

        public static FrameStats Of(byte[] bgra, int width, int height)
        {
            var stride = width * 4;
            double sum = 0, squares = 0, edges = 0;
            long count = 0, edgeCount = 0;
            static double Luma(byte[] p, int i) => 0.114 * p[i] + 0.587 * p[i + 1] + 0.299 * p[i + 2];
            for (var y = 0; y < height - 2; y += 2)
                for (var x = 0; x < width - 2; x += 2)
                {
                    var i = y * stride + x * 4;
                    var l = Luma(bgra, i);
                    sum += l;
                    squares += l * l;
                    count++;
                    edges += Math.Abs(l - Luma(bgra, i + 8)) + Math.Abs(l - Luma(bgra, i + 2 * stride));
                    edgeCount++;
                }
            if (count == 0)
                return default;
            var mean = sum / count;
            return new FrameStats(mean, Math.Sqrt(Math.Max(0, squares / count - mean * mean)), edges / edgeCount);
        }
    }

    // ---- Disco ----

    private ImageSource SaveJpeg(string key, byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        Directory.CreateDirectory(_folder);
        var file = JpegOf(key);
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(file + ".tmp"))
            encoder.Save(stream);
        File.Move(file + ".tmp", file, overwrite: true);
        return bitmap;
    }

    private static ImageSource? LoadJpeg(string file)
    {
        try
        {
            if (!File.Exists(file))
                return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void SaveIndex()
    {
        FolderThumbIndex copy;
        lock (_gate)
        {
            if (!_indexDirty)
                return;
            _indexDirty = false;
            copy = new FolderThumbIndex { Videos = new(_index.Videos) };
        }
        try
        {
            DataStore.SaveFile(_indexFile, copy);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void CleanUp()
    {
        var cutoff = DateTime.UtcNow - ForgetAfter;
        List<string> gone;
        lock (_gate)
        {
            gone = [.. _index.Videos.Where(v => v.Value.Seen < cutoff).Select(v => v.Key)];
            foreach (var key in gone)
                _index.Videos.Remove(key);
            if (gone.Count > 0)
                _indexDirty = true;
        }
        foreach (var key in gone)
            try
            {
                File.Delete(JpegOf(key));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        if (gone.Count > 0)
            _dispatcher.BeginInvoke(SaveIndex);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _saveTimer.Stop();
        SaveIndex();
    }
}
