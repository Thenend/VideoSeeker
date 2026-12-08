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
    /// <summary>Vídeos con su tira del vistazo (&lt;clave&gt;.peek.jpg) y cuándo salieron por última vez.</summary>
    public Dictionary<string, DateTime> Peeks { get; set; } = [];
}

/// <summary>Una miniatura que hacer: la automática (Time null) o la de un frame elegido a mano.</summary>
public readonly record struct FolderThumbJob(string Key, string Path, double? Time = null);

/// <summary>
/// Miniaturas del explorador de carpetas: un frame representativo de cada vídeo (el de más detalle de tres candidatos,
/// solo keyframes), en JPEG de 320 px en data\cache\videothumbs\&lt;clave&gt;.jpg, con un índice (duración, resolución,
/// fps). La clave sale del nombre, el tamaño y la fecha del archivo, sin leerlo: un vídeo que cambia se regenera y uno
/// movido de carpeta conserva la suya.
/// Se hacen de una en una en un hilo propio en el modo de segundo plano de Windows (CPU y disco con la prioridad más
/// baja), con 2 hilos de decodificación, en el orden que pida la tira (<see cref="SetWanted"/>): lo visible primero.
/// Por delante de esa cola, el vistazo de la tarjeta bajo el ratón (<see cref="RequestPeek"/>): 10 keyframes del 5 % al
/// 95 %, guardados juntos en &lt;clave&gt;.peek.jpg. Las elegidas a mano tienen su propia clave (<see cref="ManualKeyOf"/>).
/// </summary>
public sealed class FolderThumbnails : IDisposable
{
    public const int Width = 320;
    /// <summary>Frames del vistazo de una tarjeta, del 5 % al 95 % del vídeo.</summary>
    public const int PeekFrames = 10;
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
    private List<FolderThumbJob> _wanted = [];
    private readonly HashSet<string> _working = [];
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _stop = new();
    private CancellationTokenSource? _current;
    private string? _currentKey;
    private Thread? _worker;
    // Grabándose: la clave y cuándo volver a mirarlo.
    private readonly Dictionary<string, DateTime> _deferred = [];
    // Vistazo: el pedido (gana el último), el frame más cerca del cual empezar, el que se está haciendo y los frames ya
    // hechos de los que se dejaron a medias (al pasar a otra tarjeta), para no repetirlos.
    private (string Key, string Path)? _peekWanted;
    private int _peekFocus;
    private string? _peekKey;
    private CancellationTokenSource? _peekCts;
    private readonly Dictionary<string, PeekFrameData?[]> _peekPartial = [];
    private readonly List<string> _peekPartialOrder = [];
    private readonly HashSet<string> _peekFailed = [];

    private sealed record PeekFrameData(byte[] Pixels, int Width, int Height, ImageSource Image);

    /// <summary>Una miniatura nueva (en el hilo de la interfaz): su clave, lo sabido del vídeo y la imagen (null si no se pudo).</summary>
    public event Action<string, FolderThumbInfo, ImageSource?>? Ready;

    /// <summary>Para la autoprueba: lo que tardó cada una (ms) y de qué tamaño era el vídeo.</summary>
    public List<(double Ms, int Width, int Height, string Name)> Timings { get; } = [];
    /// <summary>Para la autoprueba: lo que tardó cada vistazo entero (ms).</summary>
    public List<(double Ms, int Width, int Height, string Name)> PeekTimings { get; } = [];
    /// <summary>Un frame del vistazo (en el hilo de la interfaz): la clave, cuál (0–9) y la imagen.</summary>
    public event Action<string, int, ImageSource>? PeekFrame;
    /// <summary>Para la autoprueba: si está haciendo una ahora mismo.</summary>
    public bool Busy { get { lock (_gate) return _currentKey != null || _peekKey != null; } }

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

    /// <summary>La clave de una miniatura elegida a mano: la huella del vídeo y el instante del frame.</summary>
    public static string ManualKeyOf(string fingerprint, double time)
    {
        var text = $"{fingerprint}|{time.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}";
        return "m" + Convert.ToHexString(XxHash64.Hash(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public string JpegOf(string key) => Path.Combine(_folder, key + ".jpg");

    private string PeekJpegOf(string key) => Path.Combine(_folder, key + ".peek.jpg");

    /// <summary>Dónde cae cada frame del vistazo (0–9), en fracción del vídeo.</summary>
    public static double PeekAt(int index) => 0.05 + 0.9 * index / (PeekFrames - 1);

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
            var now = DateTime.UtcNow;
            var changed = false;
            if (_index.Peeks.TryGetValue(key, out var peek) && now - peek > TimeSpan.FromDays(1))
            {
                _index.Peeks[key] = now;
                changed = true;
            }
            if (_index.Videos.TryGetValue(key, out var info) && now - info.Seen > TimeSpan.FromDays(1))
            {
                info.Seen = now;
                changed = true;
            }
            if (!changed)
                return;
            _indexDirty = true;
        }
        _saveTimer.Start();
    }

    /// <summary>Lee de disco la miniatura guardada (fuera del hilo de la interfaz); null si no está.</summary>
    public Task<ImageSource?> LoadAsync(string key) => Task.Run(() => (ImageSource?)LoadJpeg(JpegOf(key)));

    /// <summary>
    /// Las que faltan, en el orden en que hacerlas (lo visible primero, luego una pantalla a cada lado). Sustituye a la
    /// lista anterior: si la que se está haciendo ya no está, se cancela (cambiar de carpeta). Vacía, para.
    /// </summary>
    public void SetWanted(IReadOnlyList<FolderThumbJob> wanted)
    {
        lock (_gate)
        {
            _wanted = [.. wanted.Where(w => !_index.Videos.ContainsKey(w.Key))];
            if (_currentKey != null && !_wanted.Any(w => w.Key == _currentKey))
                _current?.Cancel();
        }
        if (wanted.Count > 0)
            StartWorker();
        _signal.Set();
    }

    private void StartWorker()
    {
        if (_worker != null)
            return;
        _worker = new Thread(Work) { IsBackground = true, Name = "Miniaturas de carpeta" };
        _worker.Start();
    }

    // ---- Vistazo de una tarjeta ----

    /// <summary>Si ya tiene su tira del vistazo en disco.</summary>
    public bool HasPeek(string key)
    {
        lock (_gate)
            return _index.Peeks.ContainsKey(key);
    }

    /// <summary>
    /// El ratón entró en la miniatura de un vídeo sin vistazo: se hace antes que lo demás, empezando por el frame
    /// "focus" (0–9). Si se estaba haciendo el de otra tarjeta, se deja (lo hecho se guarda para seguir luego).
    /// </summary>
    public void RequestPeek(string key, string path, int focus)
    {
        lock (_gate)
        {
            if (_index.Peeks.ContainsKey(key) || _peekFailed.Contains(key))
                return;
            _peekFocus = focus;
            if (_peekKey == key || _peekWanted?.Key == key)
                return;
            _peekWanted = (key, path);
            if (_peekKey != null)
                _peekCts?.Cancel();
        }
        StartWorker();
        _signal.Set();
    }

    /// <summary>Dónde está el ratón (0–9): el siguiente frame que se haga es el más cercano que falte.</summary>
    public void PeekFocus(int focus)
    {
        lock (_gate)
            _peekFocus = focus;
    }

    /// <summary>La tira se cerró: fuera el vistazo pedido o a medias.</summary>
    public void CancelPeek()
    {
        lock (_gate)
        {
            _peekWanted = null;
            // Solo el que se está haciendo (el de antes ya está liberado).
            if (_peekKey != null)
                _peekCts?.Cancel();
        }
    }

    /// <summary>Los 10 frames del vistazo guardado (fuera del hilo de la interfaz); null si no está.</summary>
    public Task<ImageSource[]?> LoadPeekAsync(string key) => Task.Run<ImageSource[]?>(() =>
    {
        if (LoadJpeg(PeekJpegOf(key)) is not BitmapSource strip || strip.PixelWidth < PeekFrames)
        {
            // Borrada (o rota): se olvida, para volver a hacerla.
            lock (_gate)
                _indexDirty |= _index.Peeks.Remove(key);
            return null;
        }
        var width = strip.PixelWidth / PeekFrames;
        var frames = new ImageSource[PeekFrames];
        for (var i = 0; i < PeekFrames; i++)
        {
            var frame = new CroppedBitmap(strip, new System.Windows.Int32Rect(i * width, 0, width, strip.PixelHeight));
            frame.Freeze();
            frames[i] = frame;
        }
        return frames;
    });

    // ---- Elegidas a mano ----

    /// <summary>Guarda una miniatura ya hecha (el frame elegido a mano, sacado de la caché de la GPU o de la CPU).</summary>
    public ImageSource? Put(string key, FolderThumbInfo info, byte[] pixels, int width, int height)
    {
        BitmapSource bitmap;
        try
        {
            bitmap = SaveJpeg(JpegOf(key), pixels, width, height);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        lock (_gate)
        {
            _index.Videos[key] = info;
            _indexDirty = true;
        }
        _saveTimer.Start();
        return bitmap;
    }

    /// <summary>Borra una miniatura (la elegida a mano, al volver a la automática).</summary>
    public void Forget(string key)
    {
        lock (_gate)
        {
            _index.Videos.Remove(key);
            _index.Peeks.Remove(key);
            _indexDirty = true;
        }
        DeleteFiles(key);
        _saveTimer.Start();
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
            FolderThumbJob? next = null;
            (string Key, string Path)? peek = null;
            CancellationTokenSource? cts = null;
            TimeSpan? retry = null;
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                if (_peekWanted is { } p)
                {
                    _peekWanted = null;
                    peek = p;
                    _peekKey = p.Key;
                    cts = _peekCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                }
                else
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
            if (cts == null)
            {
                WaitHandle.WaitAny(handles, retry ?? Timeout.InfiniteTimeSpan);
                continue;
            }
            try
            {
                if (peek is { } wantedPeek)
                    MakePeek(wantedPeek.Key, wantedPeek.Path, cts.Token);
                else if (next is { } item)
                    Make(item, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_gate)
                {
                    _currentKey = null;
                    _peekKey = null;
                }
                cts.Dispose();
            }
        }
    }

    private void Make(FolderThumbJob job, CancellationToken token)
    {
        var (key, path) = (job.Key, job.Path);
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
            Defer(job);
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
            // Elegida a mano (y borrada de la caché): ese frame exacto.
            image = job.Time is { } time ? decoder.Grab(time, Width, token) : Choose(decoder, token);
        }
        catch (Exception e) when (e is FFmpegException or IOException or UnauthorizedAccessException)
        {
            // Un MP4 que aún se está grabando no se puede abrir: se reintenta al rato, cuando deje de crecer.
            if (DateTime.UtcNow - written < TimeSpan.FromMinutes(2))
            {
                Defer(job);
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
                bitmap = SaveJpeg(JpegOf(key), grabbed.Pixels, grabbed.Width, grabbed.Height);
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

    private void Defer(FolderThumbJob job)
    {
        lock (_gate)
        {
            _deferred[job.Key] = DateTime.UtcNow + StillWriting;
            if (!_wanted.Any(w => w.Key == job.Key))
                _wanted.Add(job);
        }
    }

    /// <summary>
    /// Los 10 frames del vistazo, uno a uno empezando por el más cercano al ratón (avisa de cada uno en cuanto está), y
    /// al acabar, la tira entera en un JPEG. Solo keyframes, como la miniatura: uno por punto.
    /// </summary>
    private void MakePeek(string key, string path, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        PeekFrameData?[]? frames;
        lock (_gate)
        {
            if (!_peekPartial.TryGetValue(key, out frames))
            {
                frames = new PeekFrameData?[PeekFrames];
                _peekPartial[key] = frames;
                _peekPartialOrder.Add(key);
                while (_peekPartialOrder.Count > 4)
                {
                    _peekPartial.Remove(_peekPartialOrder[0]);
                    _peekPartialOrder.RemoveAt(0);
                }
            }
        }
        // Los ya hechos (de una vez anterior, a medias), por si la tarjeta los olvidó.
        for (var i = 0; i < PeekFrames; i++)
            if (frames[i] is { } done)
                PostPeek(key, i, done.Image);
        var tried = frames.Select(f => f != null).ToArray();
        var (videoWidth, videoHeight) = (0, 0);
        try
        {
            using var decoder = new Thumbnailer(path, threads: 2);
            (videoWidth, videoHeight) = (decoder.VideoWidth, decoder.VideoHeight);
            var duration = decoder.Duration;
            while (true)
            {
                int focus;
                lock (_gate)
                    focus = _peekFocus;
                var next = -1;
                for (var d = 0; d < PeekFrames && next < 0; d++)
                    foreach (var i in new[] { focus - d, focus + d })
                        if (i >= 0 && i < PeekFrames && !tried[i])
                        {
                            next = i;
                            break;
                        }
                if (next < 0)
                    break;
                token.ThrowIfCancellationRequested();
                tried[next] = true;
                var at = duration * PeekAt(next);
                var image = duration < 2 ? decoder.Grab(at, Width, token) : decoder.GrabKeyframe(at, Width, token) ?? decoder.Grab(at, Width, token);
                if (image is not { } got)
                    continue;
                var bitmap = BitmapSource.Create(got.Width, got.Height, 96, 96, PixelFormats.Bgra32, null, got.Pixels, got.Width * 4);
                bitmap.Freeze();
                frames[next] = new PeekFrameData(got.Pixels, got.Width, got.Height, bitmap);
                PostPeek(key, next, bitmap);
            }
        }
        catch (Exception e) when (e is FFmpegException or IOException or UnauthorizedAccessException)
        {
            lock (_gate)
                _peekFailed.Add(key);
            return;
        }
        // La tira: los 10 seguidos (uno que no salió, con el de al lado).
        var made = frames.Where(f => f != null).Select(f => f!).ToList();
        if (made.Count == 0)
        {
            lock (_gate)
                _peekFailed.Add(key);
            return;
        }
        var (w, h) = (made[0].Width, made[0].Height);
        var strip = new byte[w * 4 * PeekFrames * h];
        for (var i = 0; i < PeekFrames; i++)
        {
            var frame = Enumerable.Range(0, PeekFrames).Select(d => i - d >= 0 && frames[i - d] is { } a ? a : i + d < PeekFrames && frames[i + d] is { } b ? b : null)
                .First(f => f != null)!;
            if (frame.Width != w || frame.Height != h)
                frame = made[0];
            for (var y = 0; y < h; y++)
                Buffer.BlockCopy(frame.Pixels, y * w * 4, strip, (y * w * PeekFrames + i * w) * 4, w * 4);
        }
        try
        {
            SaveJpeg(PeekJpegOf(key), strip, w * PeekFrames, h);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        lock (_gate)
        {
            _index.Peeks[key] = DateTime.UtcNow;
            _indexDirty = true;
            _peekPartial.Remove(key);
            _peekPartialOrder.Remove(key);
            PeekTimings.Add((clock.Elapsed.TotalMilliseconds, videoWidth, videoHeight, Path.GetFileName(path)));
        }
        _dispatcher.BeginInvoke(() => _saveTimer.Start());
    }

    private void PostPeek(string key, int index, ImageSource image) =>
        _dispatcher.BeginInvoke(() => PeekFrame?.Invoke(key, index, image));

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

    private BitmapSource SaveJpeg(string file, byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        Directory.CreateDirectory(_folder);
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(file + ".tmp"))
            encoder.Save(stream);
        File.Move(file + ".tmp", file, overwrite: true);
        return bitmap;
    }

    private static BitmapSource? LoadJpeg(string file)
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
            copy = new FolderThumbIndex { Videos = new(_index.Videos), Peeks = new(_index.Peeks) };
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
            gone = [.. _index.Videos.Where(v => v.Value.Seen < cutoff).Select(v => v.Key)
                .Concat(_index.Peeks.Where(p => p.Value < cutoff && !_index.Videos.ContainsKey(p.Key)).Select(p => p.Key)).Distinct()];
            foreach (var key in gone)
            {
                _index.Videos.Remove(key);
                _index.Peeks.Remove(key);
            }
            if (gone.Count > 0)
                _indexDirty = true;
        }
        foreach (var key in gone)
            DeleteFiles(key);
        if (gone.Count > 0)
            _dispatcher.BeginInvoke(SaveIndex);
    }

    private void DeleteFiles(string key)
    {
        foreach (var file in new[] { JpegOf(key), PeekJpegOf(key) })
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _saveTimer.Stop();
        SaveIndex();
    }
}
