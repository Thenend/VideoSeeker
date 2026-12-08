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
    private const string GlyphFolder = "", GlyphCloud = "", GlyphFilm = "";

    public required string Path { get; init; }
    public required string Name { get; init; }
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    /// <summary>Solo en la nube: no se abre para la miniatura (se descargaría entero).</summary>
    public bool Cloud { get; init; }
    /// <summary>Clave de su miniatura (null en las carpetas y en los de la nube).</summary>
    public string? Key { get; init; }

    private ImageSource? _thumb;
    private FolderThumbInfo? _info;
    private double? _duration;
    private int _bookmarks;
    private double _progress;
    private bool _current;
    private string? _letter;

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
            Changed(nameof(Thumb), nameof(Glyph), nameof(GlyphVisibility));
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

    public string Glyph => IsFolder ? GlyphFolder : Cloud ? GlyphCloud : _thumb == null && _info is { Failed: true } ? GlyphFilm : "";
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
