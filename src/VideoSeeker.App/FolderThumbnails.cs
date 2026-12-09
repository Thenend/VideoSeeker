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

/// <summary>El vistazo guardado de un vídeo (&lt;clave&gt;.peek3.jpg): cuándo salió por última vez y el instante de cada frame.</summary>
public sealed class FolderPeekInfo
{
    public DateTime Seen { get; set; }
    public double[] Times { get; set; } = [];
}

public sealed class FolderThumbIndex
{
    public Dictionary<string, FolderThumbInfo> Videos { get; set; } = [];
    /// <summary>Vídeos con su tira del vistazo.</summary>
    public Dictionary<string, FolderPeekInfo> PeekStrips { get; set; } = [];
    /// <summary>
    /// Versión de las tiras (<see cref="FolderThumbnails.PeekVersion"/>): con otra, se borran al arrancar y se rehacen.
    /// 2: con frames repetidos en vídeos cuyo índice no tiene todos los keyframes (MP4 grabados por trozos).
    /// </summary>
    public int PeekVersion { get; set; }
    /// <summary>
    /// Los de la primera versión (&lt;clave&gt;.peek.jpg, solo keyframes: en vídeos cortos o con keyframes muy separados,
    /// frames repetidos). Se borran al arrancar y se vuelven a hacer.
    /// </summary>
    public Dictionary<string, DateTime> Peeks { get; set; } = [];
}

/// <summary>Una miniatura que hacer: la automática (Time null) o la de un frame elegido a mano.</summary>
public readonly record struct FolderThumbJob(string Key, string Path, double? Time = null, bool Visible = false);

/// <summary>
/// Miniaturas del explorador de carpetas: un frame representativo de cada vídeo (el de más detalle de tres candidatos,
/// solo keyframes), en JPEG de 320 px en data\cache\videothumbs\&lt;clave&gt;.jpg, con un índice (duración, resolución,
/// fps). La clave sale del nombre, el tamaño y la fecha del archivo, sin leerlo: un vídeo que cambia se regenera y uno
/// movido de carpeta conserva la suya.
/// Se hacen de una en una en un hilo propio en el modo de segundo plano de Windows (CPU y disco con la prioridad más
/// baja), con 2 hilos de decodificación, en el orden que pida la tira (<see cref="SetWanted"/>): lo visible primero.
/// Por delante de esa cola (la que se está haciendo se deja y se retoma luego), el vistazo de la tarjeta bajo el ratón
/// (<see cref="RequestPeek"/>): 10 frames del 5 % al 95 %, guardados juntos en &lt;clave&gt;.peek3.jpg, con el instante de
/// cada uno en el índice. Los que se dejaron a medias (el ratón pasó a otra tarjeta) se acaban después de las miniaturas
/// visibles y antes que las demás. Las elegidas a mano tienen su propia clave (<see cref="ManualKeyOf"/>).
/// </summary>
public sealed class FolderThumbnails : IDisposable
{
    public const int Width = 320;
    /// <summary>Frames del vistazo de una tarjeta, del 5 % al 95 % del vídeo.</summary>
    public const int PeekFrames = 10;
    /// <summary>Versión de las tiras del vistazo (ver <see cref="FolderThumbIndex.PeekVersion"/>).</summary>
    public const int PeekVersion = 3;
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
    // La miniatura que se dejó para hacer antes un vistazo: vuelve a la cola, la primera.
    private bool _preempted;
    private Thread? _worker;
    // Grabándose: la clave y cuándo volver a mirarlo.
    private readonly Dictionary<string, DateTime> _deferred = [];
    // Vistazo: el pedido (gana el último), el frame más cerca del cual empezar, el que se está haciendo y los frames ya
    // hechos de los que se dejaron a medias (al pasar a otra tarjeta), para no repetirlos.
    private (string Key, string Path)? _peekWanted;
    private int _peekFocus;
    private string? _peekKey;
    private string? _peekPath;
    // Vistazos dejados a medias, el último primero: se acaban en segundo plano.
    private readonly List<(string Key, string Path)> _peekPending = [];
    private CancellationTokenSource? _peekCts;
    private readonly Dictionary<string, PeekFrameData?[]> _peekPartial = [];
    private readonly List<string> _peekPartialOrder = [];
    private readonly HashSet<string> _peekFailed = [];

    private sealed record PeekFrameData(byte[] Pixels, int Width, int Height, ImageSource Image, double Time);

    /// <summary>Para la autoprueba: cada frame del vistazo pedido (vídeo, cuál, cómo salió y cuánto tardó).</summary>
    public List<string> PeekLog { get; } = [];

    /// <summary>Una miniatura nueva (en el hilo de la interfaz): su clave, lo sabido del vídeo y la imagen (null si no se pudo).</summary>
    public event Action<string, FolderThumbInfo, ImageSource?>? Ready;

    /// <summary>Para la autoprueba: lo que tardó cada una (ms) y de qué tamaño era el vídeo.</summary>
    public List<(double Ms, int Width, int Height, string Name)> Timings { get; } = [];
    /// <summary>Para la autoprueba: lo que tardó cada vistazo entero (ms).</summary>
    public List<(double Ms, int Width, int Height, string Name)> PeekTimings { get; } = [];
    /// <summary>Un frame del vistazo (en el hilo de la interfaz): la clave, cuál (0–9), la imagen y su instante.</summary>
    public event Action<string, int, ImageSource, double>? PeekFrame;
    /// <summary>Para la autoprueba: cuántas miniaturas se dejaron a medias para hacer antes un vistazo.</summary>
    public int Preemptions { get; private set; }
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
        // Al arrancar, en segundo plano: fuera los vistazos de la primera versión y, al rato, lo que lleve 6 meses sin verse.
        _ = Task.Run(async () =>
        {
            ForgetOldPeeks();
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

    private string PeekJpegOf(string key) => Path.Combine(_folder, key + $".peek{PeekVersion}.jpg");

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
            if (_index.PeekStrips.TryGetValue(key, out var peek) && now - peek.Seen > TimeSpan.FromDays(1))
            {
                peek.Seen = now;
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
            return _index.PeekStrips.ContainsKey(key);
    }

    /// <summary>
    /// El ratón entró en la miniatura de un vídeo sin vistazo: se hace antes que lo demás, empezando por el frame
    /// "focus" (0–9). Si se estaba haciendo el de otra tarjeta, se deja (lo hecho se guarda para seguir luego); si se
    /// estaba haciendo una miniatura, también (vuelve a la cola, la primera).
    /// </summary>
    public void RequestPeek(string key, string path, int focus)
    {
        lock (_gate)
        {
            if (_index.PeekStrips.ContainsKey(key) || _peekFailed.Contains(key))
                return;
            _peekFocus = focus;
            if (_peekKey == key || _peekWanted?.Key == key)
                return;
            _peekWanted = (key, path);
            _peekPending.RemoveAll(p => p.Key == key);
            if (_peekKey != null)
            {
                // El de la otra tarjeta, a medias: se acaba luego.
                _peekPending.RemoveAll(p => p.Key == _peekKey);
                _peekPending.Insert(0, (_peekKey, _peekPath!));
                if (_peekPending.Count > 12)
                    _peekPending.RemoveAt(_peekPending.Count - 1);
                _peekCts?.Cancel();
            }
            else if (_currentKey != null)
            {
                _preempted = true;
                _current?.Cancel();
            }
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

    /// <summary>Otra carpeta: los vistazos a medias de la anterior ya no se acaban (lo hecho se guarda para la próxima vez).</summary>
    public void ForgetPendingPeeks()
    {
        lock (_gate)
            _peekPending.Clear();
    }

    /// <summary>La tira se cerró: fuera el vistazo pedido o a medias.</summary>
    public void CancelPeek()
    {
        lock (_gate)
        {
            _peekWanted = null;
            _peekPending.Clear();
            // Solo el que se está haciendo (el de antes ya está liberado).
            if (_peekKey != null)
                _peekCts?.Cancel();
        }
    }

    /// <summary>Los 10 frames del vistazo guardado y sus instantes (fuera del hilo de la interfaz); null si no está.</summary>
    public Task<(ImageSource[] Frames, double[] Times)?> LoadPeekAsync(string key) => Task.Run<(ImageSource[] Frames, double[] Times)?>(() =>
    {
        double[] times;
        lock (_gate)
            times = _index.PeekStrips.TryGetValue(key, out var info) && info.Times.Length == PeekFrames ? info.Times : [];
        if (times.Length == 0 || LoadJpeg(PeekJpegOf(key)) is not BitmapSource strip || strip.PixelWidth < PeekFrames)
        {
            // Borrada (o rota): se olvida, para volver a hacerla.
            lock (_gate)
                _indexDirty |= _index.PeekStrips.Remove(key);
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
        return (frames, times);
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
            _index.PeekStrips.Remove(key);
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
                // Primero el vistazo del ratón; luego las miniaturas visibles; luego los vistazos a medias; luego las demás.
                if (_peekWanted is { } p)
                {
                    _peekWanted = null;
                    peek = p;
                }
                else
                {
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
                    _peekPending.RemoveAll(q => _index.PeekStrips.ContainsKey(q.Key) || _peekFailed.Contains(q.Key));
                    if (next is not { Visible: true } && _peekPending.Count > 0)
                    {
                        peek = _peekPending[0];
                        _peekPending.RemoveAt(0);
                        next = null;
                    }
                }
                if (peek is { } chosen)
                {
                    (_peekKey, _peekPath) = chosen;
                    cts = _peekCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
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
                // Dejada para hacer antes un vistazo: vuelve a la cola, la primera.
                lock (_gate)
                    if (_preempted && next is { } left && !_index.Videos.ContainsKey(left.Key) && !_wanted.Any(w => w.Key == left.Key))
                    {
                        _wanted.Insert(0, left);
                        Preemptions++;
                    }
            }
            finally
            {
                lock (_gate)
                {
                    _currentKey = null;
                    _peekKey = null;
                    _preempted = false;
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
    /// al acabar, la tira entera en un JPEG con el instante de cada uno en el índice.
    /// Cada frame es el de su punto o uno cerca, siempre entre el punto anterior y el suyo (así nunca se repiten y van en
    /// orden): el keyframe de antes (un solo frame, lo más barato) si cae a menos de 3/4 del hueco entre puntos; si no
    /// (vídeos cortos o con keyframes muy separados, donde varios puntos caerían en el mismo keyframe), se decodifica
    /// desde él hasta el punto, seguido (los puntos que siguen, sin volver a buscar). Con un límite por frame (en 4K con
    /// keyframes cada 10 s, llegar costaría segundos): pasado, el último al que se llegó, con su instante.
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
                while (_peekPartialOrder.Count > 12)
                {
                    _peekPartial.Remove(_peekPartialOrder[0]);
                    _peekPartialOrder.RemoveAt(0);
                }
            }
        }
        // Los ya hechos (de una vez anterior, a medias), por si la tarjeta los olvidó.
        for (var i = 0; i < PeekFrames; i++)
            if (frames[i] is { } done)
                PostPeek(key, i, done.Image, done.Time);
        var tried = frames.Select(f => f != null).ToArray();
        var (videoWidth, videoHeight) = (0, 0);
        try
        {
            using var decoder = new Thumbnailer(path, threads: 2);
            (videoWidth, videoHeight) = (decoder.VideoWidth, decoder.VideoHeight);
            var duration = decoder.Duration;
            decoder.LoadIndex();
            var gap = duration * 0.9 / (PeekFrames - 1);
            var near = gap * 0.75;
            double At(int i) => duration * PeekAt(i);
            // El índice del contenedor decide sin decodificar si el keyframe de un punto cae cerca; pero en algunos
            // archivos le faltan keyframes (MP4 grabados por trozos: el de 10 h de las muestras dice 2 en vez de miles, y
            // va creciendo según se busca). Se comprueba la primera vez que dice que un punto cae lejos: se saca su
            // keyframe igualmente y, si no es el que decía, el índice no se usa.
            var trusted = decoder.KeyframeTimes().Length >= 2;
            var verified = false;
            // Los que hay que decodificar hasta el punto (null: aún no se sabe). En vídeos de menos de 2 s, todos.
            var exact = new bool?[PeekFrames];
            bool Exact(int i)
            {
                if (exact[i] is { } known)
                    return known;
                if (duration < 2)
                    return (exact[i] = true).Value;
                if (!trusted || decoder.KeyframeBefore(At(i)) is not { } keyframe)
                    return false; // se prueba el keyframe y se mira dónde cayó
                return (exact[i] = At(i) - keyframe > near).Value;
            }
            // Orden: primero el del ratón; tras uno decodificado hasta su punto, los que falten por delante, seguidos; luego
            // los baratos (keyframe) según el ratón y, al final, los decodificados que queden, del primero en adelante
            // (seguidos otra vez). Si el ratón se mueve, otra vez el suyo primero.
            int? run = null;
            var lastFocus = -1;
            while (true)
            {
                int focus;
                lock (_gate)
                    focus = _peekFocus;
                var next = -1;
                if (focus == lastFocus && run is { } last)
                    for (var i = last + 1; i < PeekFrames && next < 0; i++)
                        if (!tried[i] && Exact(i))
                            next = i;
                if (next < 0)
                {
                    run = null;
                    IEnumerable<int> ByFocus() => Enumerable.Range(0, PeekFrames).SelectMany(d => d == 0 ? [focus] : new[] { focus - d, focus + d })
                        .Where(i => i >= 0 && i < PeekFrames && !tried[i]);
                    next = focus != lastFocus ? ByFocus().FirstOrDefault(-1)
                        : ByFocus().Where(i => !Exact(i)).FirstOrDefault(-1) is var cheap and >= 0 ? cheap
                        : Enumerable.Range(0, PeekFrames).FirstOrDefault(i => !tried[i], -1);
                    if (next < 0)
                        break;
                    lastFocus = focus;
                }
                token.ThrowIfCancellationRequested();
                tried[next] = true;
                var at = At(next);
                var frameClock = Stopwatch.StartNew();
                string how;
                (byte[] Pixels, int Width, int Height)? image = null;
                (byte[] Pixels, int Width, int Height)? farKeyframe = null;
                var farTime = double.NaN;
                var check = trusted && !verified && Exact(next);
                var claimed = check ? decoder.KeyframeBefore(at) : null;
                if (!Exact(next) || check)
                {
                    image = decoder.GrabKeyframe(at, Width, token);
                    var got = decoder.LastTime;
                    if (check && image != null && !double.IsNaN(got))
                    {
                        verified = true;
                        if (claimed is not { } c || got - c > 0.5)
                        {
                            trusted = false;
                            Array.Clear(exact);
                        }
                    }
                    // Lejos del punto (o pasado), no vale: se decodifica hasta él (si no se puede, se queda este).
                    if (image != null && (double.IsNaN(got) || at - got > near || got - at > gap * 0.2))
                    {
                        (farKeyframe, farTime, image) = (image, got, null);
                    }
                    how = image != null ? "keyframe" : "lejos";
                    if (image == null)
                        exact[next] = true;
                }
                else
                    how = "índice";
                if (image == null)
                {
                    image = decoder.Grab(at, Width, token, sequential: true, pastKeyframes: trusted, budget: ExactBudget);
                    run = next;
                    how += image == null ? ", sin frame" : frameClock.Elapsed >= ExactBudget ? ", decodificado hasta el límite" : ", decodificado";
                    if (image == null && farKeyframe != null)
                    {
                        image = farKeyframe;
                        how += ", el keyframe";
                    }
                }
                else
                    run = null;
                var time = image == null ? double.NaN : ReferenceEquals(image?.Pixels, farKeyframe?.Pixels) ? farTime
                    : double.IsNaN(decoder.LastTime) ? at : decoder.LastTime;
                lock (_gate)
                    PeekLog.Add($"{Path.GetFileName(path)} {next}: punto {at:0.0} s -> {(image == null ? "nada" : $"{time:0.0} s")} ({how}) en {frameClock.ElapsedMilliseconds} ms");
                if (image is not { } frame)
                    continue;
                var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Pixels, frame.Width * 4);
                bitmap.Freeze();
                frames[next] = new PeekFrameData(frame.Pixels, frame.Width, frame.Height, bitmap, time);
                PostPeek(key, next, bitmap, time);
            }
        }
        catch (Exception e) when (e is FFmpegException or IOException or UnauthorizedAccessException)
        {
            lock (_gate)
                _peekFailed.Add(key);
            return;
        }
        // La tira: los 10 seguidos (uno que no salió, con el de al lado, y su instante).
        var made = frames.Where(f => f != null).Select(f => f!).ToList();
        if (made.Count == 0)
        {
            lock (_gate)
                _peekFailed.Add(key);
            return;
        }
        // Uno que de verdad no salió: el de al lado más cercano (también en la tarjeta, para que no quede un hueco).
        for (var i = 0; i < PeekFrames; i++)
            if (frames[i] == null)
            {
                frames[i] = Enumerable.Range(1, PeekFrames).Select(d => i - d >= 0 && frames[i - d] is { } a ? a
                    : i + d < PeekFrames && frames[i + d] is { } b ? b : null).First(f => f != null);
                PostPeek(key, i, frames[i]!.Image, frames[i]!.Time);
            }
        var (w, h) = (made[0].Width, made[0].Height);
        var strip = new byte[w * 4 * PeekFrames * h];
        var times = new double[PeekFrames];
        for (var i = 0; i < PeekFrames; i++)
        {
            var frame = Enumerable.Range(0, PeekFrames).Select(d => i - d >= 0 && frames[i - d] is { } a ? a : i + d < PeekFrames && frames[i + d] is { } b ? b : null)
                .First(f => f != null)!;
            if (frame.Width != w || frame.Height != h)
                frame = made[0];
            times[i] = frame.Time;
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
            _index.PeekStrips[key] = new FolderPeekInfo { Seen = DateTime.UtcNow, Times = times };
            _index.PeekVersion = PeekVersion;
            _indexDirty = true;
            _peekPartial.Remove(key);
            _peekPartialOrder.Remove(key);
            PeekTimings.Add((clock.Elapsed.TotalMilliseconds, videoWidth, videoHeight, Path.GetFileName(path)));
        }
        _dispatcher.BeginInvoke(() => _saveTimer.Start());
    }

    // Lo más que se decodifica para llegar a un punto del vistazo (luego, el frame al que se llegó).
    private static readonly TimeSpan ExactBudget = TimeSpan.FromSeconds(1);

    private void PostPeek(string key, int index, ImageSource image, double time) =>
        _dispatcher.BeginInvoke(() => PeekFrame?.Invoke(key, index, image, time));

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
            copy = new FolderThumbIndex { Videos = new(_index.Videos), PeekStrips = new(_index.PeekStrips), PeekVersion = _index.PeekVersion };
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
                .Concat(_index.PeekStrips.Where(p => p.Value.Seen < cutoff && !_index.Videos.ContainsKey(p.Key)).Select(p => p.Key)).Distinct()];
            foreach (var key in gone)
            {
                _index.Videos.Remove(key);
                _index.PeekStrips.Remove(key);
            }
            if (gone.Count > 0)
                _indexDirty = true;
        }
        foreach (var key in gone)
            DeleteFiles(key);
        if (gone.Count > 0)
            _dispatcher.BeginInvoke(SaveIndex);
    }

    // Los vistazos de otra versión: fuera (se vuelven a hacer al pasar el ratón).
    private void ForgetOldPeeks()
    {
        List<string> old;
        lock (_gate)
        {
            if (_index.PeekVersion == PeekVersion && _index.Peeks.Count == 0)
                return;
            old = [.. _index.Peeks.Keys.Concat(_index.PeekStrips.Keys).Distinct()];
            _index.Peeks.Clear();
            _index.PeekStrips.Clear();
            _index.PeekVersion = PeekVersion;
            _indexDirty = true;
        }
        foreach (var key in old)
            for (var version = 1; version < PeekVersion; version++)
                try
                {
                    File.Delete(Path.Combine(_folder, key + (version == 1 ? ".peek.jpg" : $".peek{version}.jpg")));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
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
