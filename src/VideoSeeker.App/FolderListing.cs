using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace VideoSeeker.App;

/// <summary>Una tarjeta del explorador de carpetas: una subcarpeta o un vídeo.</summary>
public sealed class FolderItem : INotifyPropertyChanged
{
    // Iconos (Segoe Fluent Icons): carpeta, nube (solo en la nube) y película (no se puede leer).
    private const string GlyphFolder = "", GlyphCloud = "", GlyphFilm = "", GlyphDrive = "", GlyphNetwork = "";

    public required string Path { get; init; }
    public required string Name { get; init; }
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    /// <summary>Solo en la nube: no se abre para la miniatura (se descargaría entero).</summary>
    public bool Cloud { get; init; }
    /// <summary>Clave de su miniatura automática y del vistazo (null en las carpetas y en los de la nube).</summary>
    public string? Key { get; init; }
    /// <summary>Una unidad (C:, D:…) en la vista de unidades; con <see cref="Network"/>, de red.</summary>
    public bool IsDrive { get; init; }
    public bool Network { get; init; }
    /// <summary>Su huella en la biblioteca, si se abrió alguna vez (para la miniatura elegida a mano).</summary>
    public string? Fingerprint { get; set; }

    private string? _manualKey;
    /// <summary>La miniatura elegida a mano (clave e instante); null, la automática.</summary>
    public string? ManualKey => _manualKey;
    public double? ManualTime { get; private set; }
    /// <summary>La clave de la miniatura que se enseña: la elegida a mano o la automática.</summary>
    public string? ThumbKey => _manualKey ?? Key;

    /// <summary>Cambia entre la miniatura elegida a mano y la automática: la que había se suelta.</summary>
    public void SetManual(string? key, double? time)
    {
        if (_manualKey == key)
            return;
        _manualKey = key;
        ManualTime = time;
        Thumb = null;
        Info = null;
    }

    private ImageSource? _thumb;
    private FolderThumbInfo? _info;
    private double? _duration;
    private int _bookmarks;
    private double _progress;
    private bool _current;
    private string? _letter;
    private ImageSource? _peekImage;
    private int _peekIndex = -1;
    private bool[] _peekReady = new bool[FolderThumbnails.PeekFrames];
    private string _peekTime = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed(params string[] names)
    {
        foreach (var name in names)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public ImageSource? Thumb
    {
        get => _thumb;
        set
        {
            if (_thumb == value)
                return;
            _thumb = value;
            Changed(nameof(Thumb), nameof(DisplayThumb), nameof(Glyph), nameof(GlyphVisibility));
        }
    }

    /// <summary>Lo que se supo al hacer la miniatura (duración, resolución, fps; o que no se puede leer).</summary>
    public FolderThumbInfo? Info
    {
        get => _info;
        set
        {
            _info = value;
            Changed(nameof(Info), nameof(Glyph), nameof(GlyphVisibility), nameof(DurationText), nameof(DurationVisibility), nameof(ToolTipText));
        }
    }

    /// <summary>Duración ya conocida por la biblioteca (vídeos abiertos antes), mientras no hay miniatura.</summary>
    public double? KnownDuration
    {
        get => _duration;
        set
        {
            _duration = value;
            Changed(nameof(DurationText), nameof(DurationVisibility));
        }
    }

    public int Bookmarks
    {
        get => _bookmarks;
        set
        {
            if (_bookmarks == value)
                return;
            _bookmarks = value;
            Changed(nameof(Bookmarks), nameof(BookmarksText), nameof(BookmarksVisibility));
        }
    }

    /// <summary>Hasta dónde se vio, de 0 a 1 (la línea azul bajo la miniatura).</summary>
    public double Progress
    {
        get => _progress;
        set
        {
            if (Math.Abs(_progress - value) < 1e-4)
                return;
            _progress = value;
            Changed(nameof(Progress), nameof(ProgressVisibility), nameof(ProgressWidth), nameof(RestWidth));
        }
    }

    /// <summary>El vídeo abierto (recuadrado en azul).</summary>
    public bool IsCurrent
    {
        get => _current;
        set
        {
            if (_current == value)
                return;
            _current = value;
            Changed(nameof(IsCurrent));
        }
    }

    /// <summary>Comparando: "A" o "B" en las tarjetas de los dos vídeos; null en las demás.</summary>
    public string? Letter
    {
        get => _letter;
        set
        {
            if (_letter == value)
                return;
            _letter = value;
            Changed(nameof(Letter), nameof(LetterVisibility));
        }
    }

    /// <summary>Lo que enseña la miniatura: el frame del vistazo bajo el ratón o la de siempre.</summary>
    public ImageSource? DisplayThumb => _peekImage ?? _thumb;

    /// <summary>Vistazo: el frame más cercano ya hecho al punto del ratón; null, la miniatura de siempre.</summary>
    public ImageSource? PeekImage
    {
        get => _peekImage;
        set
        {
            if (_peekImage == value)
                return;
            _peekImage = value;
            Changed(nameof(PeekImage), nameof(DisplayThumb));
        }
    }

    /// <summary>Vistazo: cuál de los 10 frames toca (el segmento azul de abajo); -1 sin vistazo.</summary>
    public int PeekIndex
    {
        get => _peekIndex;
        set
        {
            if (_peekIndex == value)
                return;
            _peekIndex = value;
            Changed(nameof(PeekIndex), nameof(PeekVisibility), nameof(PeekSegments));
        }
    }

    /// <summary>Vistazo: los frames ya hechos (sus segmentos abajo se van llenando).</summary>
    public void SetPeekReady(bool[] ready)
    {
        if (_peekReady.AsSpan().SequenceEqual(ready))
            return;
        _peekReady = [.. ready];
        Changed(nameof(PeekSegments));
    }

    /// <summary>Vistazo: el instante del frame que se ve, en una esquina; vacío si aún no hay ninguno.</summary>
    public string PeekTime
    {
        get => _peekTime;
        set
        {
            if (_peekTime == value)
                return;
            _peekTime = value;
            Changed(nameof(PeekTime), nameof(PeekTimeVisibility));
        }
    }

    public Visibility PeekVisibility => _peekIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PeekTimeVisibility => _peekIndex >= 0 && _peekTime.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    // Los 10 segmentos de abajo: el del ratón en azul (apagado si aún no está), los hechos en claro y los que faltan,
    // oscuros.
    private static readonly Brush SegmentReady = Frozen(Color.FromArgb(0xB0, 0xE6, 0xE8, 0xEC));
    private static readonly Brush SegmentMissing = Frozen(Color.FromArgb(0x50, 0x80, 0x84, 0x8C));
    private static Brush? _segmentCurrent, _segmentWaiting;

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public IReadOnlyList<Brush> PeekSegments
    {
        get
        {
            var accent = (Application.Current?.TryFindResource("Accent") as SolidColorBrush)?.Color ?? Color.FromRgb(0x3B, 0x8E, 0xEA);
            _segmentCurrent ??= Frozen(accent);
            _segmentWaiting ??= Frozen(Color.FromArgb(0x70, accent.R, accent.G, accent.B));
            var segments = new Brush[FolderThumbnails.PeekFrames];
            for (var i = 0; i < segments.Length; i++)
                segments[i] = i == _peekIndex ? _peekReady[i] ? _segmentCurrent : _segmentWaiting : _peekReady[i] ? SegmentReady : SegmentMissing;
            return segments;
        }
    }

    public string Glyph => IsDrive ? Network ? GlyphNetwork : GlyphDrive : IsFolder ? GlyphFolder : Cloud ? GlyphCloud : _thumb == null && _info is { Failed: true } ? GlyphFilm : "";
    public Visibility GlyphVisibility => Glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private double Duration => _info is { Failed: false, Duration: > 0 } info ? info.Duration : _duration ?? 0;
    public string DurationText => Duration > 0 ? TimeFormat.Format(Duration, withMilliseconds: false) : "";
    public Visibility DurationVisibility => Duration > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string BookmarksText => _bookmarks.ToString(CultureInfo.InvariantCulture);
    public Visibility BookmarksVisibility => _bookmarks > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ProgressVisibility => _progress > 0 ? Visibility.Visible : Visibility.Collapsed;
    public GridLength ProgressWidth => new(_progress, GridUnitType.Star);
    public GridLength RestWidth => new(1 - _progress, GridUnitType.Star);
    public Visibility LetterVisibility => _letter != null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Nombre, fecha y tamaño; resolución y fps si se saben; y por qué no hay miniatura si no la hay.</summary>
    public string ToolTipText
    {
        get
        {
            if (IsDrive)
                return Name;
            var lines = new List<string> { Name, Modified.ToLocalTime().ToString("g", Loc.Culture) + (IsFolder ? "" : " · " + FolderListing.SizeText(Size)) };
            if (_info is { Failed: false, Width: > 0 } info)
                lines.Add($"{info.Width} × {info.Height}" + (info.Fps > 0 ? $" · {info.Fps.ToString("0.###", Loc.Culture)} fps" : ""));
            if (Cloud)
                lines.Add(S.FolderCloudTip);
            else if (_info is { Failed: true })
                lines.Add(S.FolderUnreadableTip);
            return string.Join(Environment.NewLine, lines);
        }
    }
}

/// <summary>Lo que hay en una carpeta para el explorador: subcarpetas y vídeos, en el orden elegido.</summary>
public static class FolderListing
{
    public const string SortDate = "date", SortName = "name", SortSize = "size";
    /// <summary>La vista de unidades (al subir desde la raíz de una): no es una carpeta.</summary>
    public const string DrivesPath = "::drives";

    /// <summary>Las mismas extensiones que «Abrir vídeo».</summary>
    private static readonly HashSet<string> Extensions = new(FileAssociations.Extensions, StringComparer.OrdinalIgnoreCase);

    public static bool IsVideo(string path) => Extensions.Contains(System.IO.Path.GetExtension(path));

    // Solo en la nube (OneDrive y parecidos): abrirlo lo descargaría entero.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>Subcarpetas y vídeos de "folder" (sin ocultos ni de sistema), ordenados. Lanza si no se puede leer.</summary>
    public static List<FolderItem> List(string folder, string sort, bool descending, Func<string, long, DateTime, string> keyOf)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
        };
        var folders = new List<FolderItem>();
        var videos = new List<FolderItem>();
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            if (entry is DirectoryInfo dir)
                folders.Add(new FolderItem { Path = dir.FullName, Name = dir.Name, IsFolder = true, Modified = dir.LastWriteTimeUtc });
            else if (entry is FileInfo file && IsVideo(file.Name))
            {
                var cloud = (file.Attributes & (RecallOnOpen | RecallOnDataAccess | FileAttributes.Offline)) != 0;
                videos.Add(new FolderItem
                {
                    Path = file.FullName, Name = file.Name, Size = file.Length, Modified = file.LastWriteTimeUtc, Cloud = cloud,
                    Key = cloud ? null : keyOf(file.FullName, file.Length, file.LastWriteTimeUtc),
                });
            }
        }
        // Las carpetas siempre delante, con el mismo orden (por tamaño, que no tienen, por nombre).
        Sort(folders, sort == SortSize ? SortName : sort, descending && sort != SortSize);
        Sort(videos, sort, descending);
        folders.AddRange(videos);
        return folders;
    }

    /// <summary>
    /// Las unidades (nombre y letra). La etiqueta de una unidad de red desconectada o de un lector sin disco puede tardar:
    /// cada una se pregunta aparte y las que no contestan en "timeout" salen solo con la letra.
    /// </summary>
    public static List<FolderItem> Drives(TimeSpan timeout)
    {
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        var labels = drives.Select(d => Task.Run(() =>
        {
            try
            {
                return d.IsReady ? d.VolumeLabel : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        })).ToArray();
        Task.WaitAll(labels, timeout);
        var items = new List<FolderItem>();
        for (var i = 0; i < drives.Length; i++)
        {
            var letter = drives[i].Name.TrimEnd('\\');
            var label = labels[i].IsCompletedSuccessfully ? labels[i].Result : null;
            var type = drives[i].DriveType;
            var name = label is { Length: > 0 } ? $"{label} ({letter})" : type == DriveType.Fixed ? $"{S.FolderLocalDisk} ({letter})" : letter;
            items.Add(new FolderItem { Path = drives[i].Name, Name = name, IsFolder = true, IsDrive = true, Network = type == DriveType.Network });
        }
        return items;
    }

    private static void Sort(List<FolderItem> items, string sort, bool descending)
    {
        Comparison<FolderItem> compare = sort switch
        {
            SortName => (a, b) => NaturalCompare(a.Name, b.Name),
            SortSize => (a, b) => a.Size != b.Size ? a.Size.CompareTo(b.Size) : NaturalCompare(a.Name, b.Name),
            _ => (a, b) => a.Modified != b.Modified ? a.Modified.CompareTo(b.Modified) : NaturalCompare(a.Name, b.Name),
        };
        items.Sort(descending ? (a, b) => compare(b, a) : compare);
    }

    /// <summary>Como el Explorador: «clip 2» antes que «clip 10».</summary>
    public static int NaturalCompare(string a, string b) => StrCmpLogicalW(a, b);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string a, string b);

    /// <summary>«850 MB», «1,2 GB».</summary>
    public static string SizeText(long bytes)
    {
        const double MB = 1024 * 1024, GB = MB * 1024;
        return bytes >= GB
            ? $"{(bytes / GB).ToString(bytes >= 100 * GB ? "0" : "0.0", Loc.Culture)} {S.GigabytesUnit}"
            : $"{Math.Max(0.1, bytes / MB).ToString(bytes >= 100 * MB ? "0" : "0.0", Loc.Culture)} {S.MegabytesUnit}";
    }
}
