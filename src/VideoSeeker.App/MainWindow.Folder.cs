using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VideoSeeker.App.Data;
using VideoSeeker.Inspect;

namespace VideoSeeker.App;

/// <summary>
/// Explorador de carpetas: una tira arriba, a todo el ancho (Ctrl + E o el botón junto a «Abrir vídeo»), con las
/// subcarpetas y los vídeos de una carpeta, cada vídeo con una miniatura representativa (<see cref="FolderThumbnails"/>).
/// Enseña la carpeta del vídeo abierto y la sigue cuando se abre otro por cualquier camino. Un clic en un vídeo lo abre
/// como a mano (donde se dejó, al historial, el panel a «Este vídeo») y el teclado vuelve al vídeo; con la tira teniendo
/// el teclado (Ctrl + E): ← → Inicio Fin, Intro abre sin soltarlo, Esc o un clic fuera lo devuelven. Ctrl + Re Pág /
/// Av Pág, el vídeo anterior / siguiente de la carpeta en el mismo orden (también con la tira cerrada).
/// Fase 2: vistazo al mover el ratón por una miniatura (10 frames), miniatura elegida a mano (menú de la imagen),
/// buscador de la carpeta (Ctrl + F con el teclado en la tira) y, en la ruta, unidades y carpetas recientes (▾); al
/// subir desde la raíz de una unidad, las unidades como tarjetas.
/// </summary>
public partial class MainWindow
{
    private const double MinFolderThumb = 54, MaxFolderThumb = 270;
    // Lo que añade cada tarjeta a su miniatura a lo ancho: borde (2 + 2), relleno (3 + 3) y separación (4).
    private const double FolderCardChrome = 14;
    private const int MaxRecentFolders = 10;

    private FolderThumbnails _folderThumbs = null!;
    /// <summary>Todas las tarjetas de la carpeta, en orden (Ctrl + Re Pág / Av Pág van por estas).</summary>
    private List<FolderItem> _folderAll = [];
    /// <summary>Las que se ven: las que pasan el buscador.</summary>
    private ObservableCollection<FolderItem> _folderItems = [];
    /// <summary>La carpeta que enseña la tira (null hasta abrirla por primera vez; <see cref="FolderListing.DrivesPath"/>, las unidades).</summary>
    private string? _folderPath;
    // El vídeo abierto cambió de carpeta con la tira cerrada: al abrirla, va a la suya.
    private bool _folderFollowPending;
    private int _folderGeneration;
    private bool _folderUnavailable;
    private FileSystemWatcher? _folderWatcher;
    private readonly DispatcherTimer _folderRelistTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _folderSizeSave = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _folderWantedQueued;
    private readonly HashSet<string> _folderLoading = [];
    // Al acabar de listar, darle el teclado a la tira (Ctrl + E antes de tener las tarjetas).
    private bool _folderFocusPending;
    // Pulsado sobre una tarjeta: para abrirla al soltar o arrastrarla (al pasar el umbral).
    private FolderItem? _folderPress;
    private Point _folderPressAt;
    private bool _folderHadKeyboard, _folderDragging;
    // Buscador: el texto sin tildes ni mayúsculas.
    private string _folderFilter = "";
    // Vistazo: los frames de los últimos vídeos por los que pasó el ratón (null los que faltan) y la tarjeta de ahora.
    private readonly Dictionary<string, ImageSource?[]> _peekFrames = [];
    private readonly Dictionary<string, double[]> _peekTimes = [];
    private readonly List<string> _peekOrder = [];
    private FolderItem? _peekItem;

    /// <summary>Para la autoprueba: cuántas veces se rehízo la lista y se recolocó el desplazamiento.</summary>
    private int _folderListings;

    private bool FolderShowsDrives => _folderPath == FolderListing.DrivesPath;

    // La misma carpeta (la vista de unidades no es una ruta).
    private static bool SameFolder(string a, string b) =>
        a == FolderListing.DrivesPath || b == FolderListing.DrivesPath ? a == b : DataStore.SamePath(a, b);

    private void InitFolder()
    {
        _folderThumbs = new FolderThumbnails(_store.Folder, _ffmpegReady, Dispatcher);
        _folderThumbs.Ready += OnFolderThumbReady;
        _folderThumbs.PeekFrame += OnFolderPeekFrame;
        FolderList.ItemsSource = _folderItems;
        ApplyFolderThumbSize(_store.Settings.FolderThumbHeight);
        _folderRelistTimer.Tick += (_, _) =>
        {
            _folderRelistTimer.Stop();
            if (FolderReveal.IsOpen && _folderPath != null)
                NavigateFolder(_folderPath, keepScroll: true);
        };
        _folderSizeSave.Tick += (_, _) =>
        {
            _folderSizeSave.Stop();
            _store.SaveSettings();
        };
        FolderList.PreviewMouseWheel += OnFolderWheel;
        FolderList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueFolderWanted()));
        FolderList.PreviewKeyDown += OnFolderListKeyDown;
        FolderList.PreviewMouseLeftButtonDown += OnFolderMouseDown;
        FolderList.PreviewMouseMove += OnFolderMouseMove;
        FolderList.PreviewMouseLeftButtonUp += OnFolderMouseUp;
        FolderList.PreviewMouseRightButtonUp += OnFolderRightClick;
        FolderList.PreviewMouseDown += OnFolderMiddleDown;
        FolderList.PreviewMouseUp += OnFolderMiddleUp;
        FolderList.LostMouseCapture += (_, _) => EndFolderPan();
        FolderList.MouseLeave += (_, _) => EndFolderPeek();
        FolderList.SizeChanged += (_, _) => QueueFolderWanted();
        FolderPathHost.SizeChanged += (_, _) => FitFolderPath();
        FolderSearch.TextChanged += OnFolderSearchChanged;
        FolderSearch.PreviewKeyDown += OnFolderSearchKeyDown;
        // Arrastrando una tarjeta: soltarla en la propia tira no hace nada (fuera, en la imagen, abre o compara).
        FolderStrip.PreviewDragOver += (_, e) =>
        {
            if (!_folderDragging)
                return;
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        };
        FolderStrip.PreviewDrop += (_, e) => e.Handled |= _folderDragging;
        SetupFolderGrip();
        UpdateFolderSortText();
        if (_store.Settings.FolderStripOpen)
        {
            FolderReveal.SetOpen(true, animate: false);
            // Sin vídeo, la última carpeta; con vídeo, la suya al abrirlo (FolderFollowVideo).
            if (_initialPath == null)
                NavigateFolder(StartFolder());
        }
        UpdateFolderButton();
    }

    // La última carpeta vista o, si ya no está o es la primera vez, la de vídeos del usuario.
    private string StartFolder() =>
        _store.Settings.FolderLast is { Length: > 0 } last ? last : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

    private void UpdateFolderButton() =>
        FolderStripButton.Foreground = (Brush)FindResource(FolderReveal.IsOpen ? "Accent" : "Fg");

    // ---- Abrir y cerrar ----

    private void OnFolderStripButtonClick(object sender, RoutedEventArgs e) => ShowFolderStrip(!FolderReveal.IsOpen);

    private void OnFolderCloseClick(object sender, RoutedEventArgs e) => ShowFolderStrip(false);

    /// <summary>Ctrl + E: la abre y le da el teclado; abierta, le da el teclado; con el teclado, la cierra.</summary>
    private void OnFolderShortcut()
    {
        if (FolderReveal.IsOpen && FolderStrip.IsKeyboardFocusWithin)
        {
            ShowFolderStrip(false);
            return;
        }
        ShowFolderStrip(true);
        FocusFolderList();
    }

    private void ShowFolderStrip(bool open)
    {
        var was = FolderReveal.IsOpen;
        FolderReveal.SetOpen(open);
        if (_store.Settings.FolderStripOpen != open)
        {
            _store.Settings.FolderStripOpen = open;
            _store.SaveSettings();
        }
        UpdateFolderButton();
        if (open && !was)
        {
            // La carpeta del vídeo abierto (si se cambió de vídeo con la tira cerrada o es la primera vez); si no, la que
            // tenía, leída otra vez (pudo cambiar mientras tanto).
            var videoFolder = _currentPath != null ? Path.GetDirectoryName(Path.GetFullPath(_currentPath)) : null;
            var target = videoFolder != null && (_folderFollowPending || _folderPath == null) ? videoFolder : _folderPath ?? StartFolder();
            _folderFollowPending = false;
            NavigateFolder(target, reveal: _currentPath, keepScroll: _folderPath != null && SameFolder(target, _folderPath));
        }
        else if (!open && was)
        {
            if (FolderStrip.IsKeyboardFocusWithin)
                ReturnFocusToVideo();
            _folderThumbs.SetWanted([]);
            _folderThumbs.CancelPeek();
            EndFolderPeek();
            StopWatchingFolder();
        }
    }

    /// <summary>Le da el teclado a la tira: a la tarjeta seleccionada, la del vídeo abierto o la primera.</summary>
    private void FocusFolderList()
    {
        if (_folderItems.Count == 0)
        {
            _folderFocusPending = true;
            FolderList.Focus();
            return;
        }
        _folderFocusPending = false;
        var selected = FolderList.SelectedItem as FolderItem;
        var target = (selected != null && _folderItems.Contains(selected) ? selected : null) ?? _folderItems.FirstOrDefault(i => i.IsCurrent) ?? _folderItems[0];
        FocusFolderItem(target);
    }

    private void FocusFolderItem(FolderItem item)
    {
        FolderList.SelectedItem = item;
        FolderList.ScrollIntoView(item);
        FolderList.UpdateLayout();
        if (FolderList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container)
            container.Focus();
        else
            FolderList.Focus();
    }

    // ---- Seguir al vídeo abierto ----

    /// <summary>Se abrió un vídeo (por cualquier camino): la tira va a su carpeta y lo recuadra.</summary>
    private void FolderFollowVideo(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (folder == null)
            return;
        var same = _folderPath != null && SameFolder(folder, _folderPath);
        if (!FolderReveal.IsOpen)
        {
            _folderFollowPending = !same;
            return;
        }
        if (!same)
            NavigateFolder(folder, reveal: path);
        else
            MarkFolderCurrent(scroll: true);
    }

    /// <summary>El vídeo abierto recuadrado (y, con "scroll", a la vista); comparando, las letras A y B.</summary>
    private void MarkFolderCurrent(bool scroll = false)
    {
        var current = _currentPath != null ? Path.GetFullPath(_currentPath) : null;
        var b = _compare?.Path is { } other ? Path.GetFullPath(other) : null;
        FolderItem? shown = null;
        foreach (var item in _folderAll)
        {
            var isCurrent = !item.IsFolder && current != null && string.Equals(item.Path, current, StringComparison.OrdinalIgnoreCase);
            item.IsCurrent = isCurrent;
            var isB = !item.IsFolder && b != null && string.Equals(item.Path, b, StringComparison.OrdinalIgnoreCase);
            item.Letter = b == null ? null : isCurrent && isB ? "A B" : isCurrent ? "A" : isB ? "B" : null;
            if (isCurrent)
            {
                shown = item;
                // La miniatura elegida a mano del abierto, aunque la carpeta se leyera con otra ruta en la biblioteca
                // (renombrado o movido: la biblioteca lo sabe al abrirlo).
                if (_bookmarks?.Fingerprint is { } fingerprint && _current is { } entry
                    && _store.Library.Videos.TryGetValue(fingerprint, out var known) && ReferenceEquals(known, entry))
                {
                    item.Fingerprint = fingerprint;
                    var manual = entry.ThumbTime is { } time ? FolderThumbnails.ManualKeyOf(fingerprint, time) : null;
                    if (item.ManualKey != manual)
                    {
                        item.SetManual(manual, entry.ThumbTime);
                        QueueFolderWanted();
                    }
                }
                if (_current != null)
                    item.Progress = _duration > 0 ? Math.Clamp(_position / _duration, 0, 1) : item.Progress;
                if (_bookmarks != null)
                    item.Bookmarks = _bookmarks.Items.Count;
            }
        }
        if (scroll && shown != null && _folderItems.Contains(shown))
            FolderList.ScrollIntoView(shown);
    }

    // Lo que cambia del vídeo abierto mientras se ve: sus bookmarks y hasta dónde se vio.
    private void UpdateFolderCurrentCard()
    {
        if (!FolderReveal.IsOpen)
            return;
        foreach (var item in _folderAll)
            if (item.IsCurrent)
            {
                if (_bookmarks != null)
                    item.Bookmarks = _bookmarks.Items.Count;
                if (_duration > 0)
                    item.Progress = Math.Clamp(_position / _duration, 0, 1);
            }
    }

    // ---- Leer una carpeta ----

    // Lo que la biblioteca sabe de un vídeo de la carpeta (sin abrirlo).
    private readonly record struct FolderKnown(int Bookmarks, double Progress, double Duration, string Fingerprint, double? ThumbTime);

    /// <summary>
    /// Va a una carpeta (si ya no está, a la primera de arriba que exista, con aviso) y la lee en segundo plano. Con
    /// "reveal", ese archivo o carpeta queda a la vista; con "keepScroll" (la misma carpeta, releída), donde se estaba.
    /// <see cref="FolderListing.DrivesPath"/> enseña las unidades.
    /// </summary>
    private async void NavigateFolder(string folder, string? reveal = null, bool keepScroll = false)
    {
        var generation = ++_folderGeneration;
        var sort = _store.Settings.FolderSort;
        var descending = _store.Settings.FolderSortDescending;
        // Lo que ya se sabe de cada vídeo (biblioteca: huella, hasta dónde se vio, duración y miniatura elegida): copia para leerla fuera.
        var known = _store.Library.Videos.Select(v => (Key: v.Key, v.Value.Path, v.Value.LastPosition, v.Value.Duration, v.Value.ThumbTime)).ToList();
        var collection = BookmarkCollections.PathOf(_store, _store.Settings.BookmarkCollection);
        var currentKey = _bookmarks?.Fingerprint;
        var drives = folder == FolderListing.DrivesPath;
        var result = await Task.Run(() =>
        {
            var counts = new Dictionary<FolderItem, FolderKnown>();
            // Las unidades: una de red desconectada puede tardar en contestar.
            if (drives)
                return (Items: (List<FolderItem>?)FolderListing.Drives(TimeSpan.FromSeconds(1.5)), Shown: folder, Gone: (string?)null, Counts: counts);
            string? gone = null;
            var shown = folder;
            while (!Directory.Exists(shown))
            {
                gone ??= shown;
                if (Path.GetDirectoryName(shown) is not { } parent)
                {
                    shown = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                    break;
                }
                shown = parent;
            }
            List<FolderItem>? items;
            try
            {
                items = FolderListing.List(shown, sort, descending, FolderThumbnails.KeyOf);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            {
                items = null;
            }
            // Bookmarks, hasta dónde se vio y la miniatura elegida: de la biblioteca, sin abrir los vídeos.
            var byPath = new Dictionary<string, (string Key, double Position, double Duration, double? ThumbTime)>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in known)
                if (k.Path.Length > 0)
                    byPath[k.Path] = (k.Key, k.LastPosition, k.Duration, k.ThumbTime);
            foreach (var item in items ?? [])
            {
                if (item.IsFolder || !byPath.TryGetValue(item.Path, out var entry))
                    continue;
                var count = 0;
                if (entry.Key != currentKey && DataStore.LoadFile<BookmarkFile>(Path.Combine(collection, entry.Key + ".json")) is { } file)
                    count = file.Bookmarks.Count;
                var progress = entry.Duration > 0 && entry.Position > 0 ? Math.Clamp(entry.Position / entry.Duration, 0, 1) : 0;
                counts[item] = new FolderKnown(count, progress, entry.Duration, entry.Key, entry.ThumbTime);
            }
            return (Items: items, Shown: shown, Gone: gone, Counts: counts);
        });
        if (generation != _folderGeneration)
            return;
        if (result.Gone != null)
            ShowToast(S.FolderGone(Path.GetFileName(Path.TrimEndingDirectorySeparator(result.Gone)) is { Length: > 0 } name ? name : result.Gone));
        else if (result.Items == null)
            ShowToast(S.FolderUnavailable);
        var sameFolder = _folderPath != null && SameFolder(result.Shown, _folderPath);
        _folderPath = result.Shown;
        if (!drives)
            RememberFolder(result.Shown);
        // Otra carpeta: el buscador se vacía y los vistazos a medias de la anterior ya no se acaban.
        if (!sameFolder)
        {
            ClearFolderFilter();
            _folderThumbs.ForgetPendingPeeks();
        }
        var items = result.Items ?? [];
        foreach (var (item, data) in result.Counts)
        {
            item.Bookmarks = data.Bookmarks;
            item.Progress = data.Progress;
            if (data.Duration > 0)
                item.KnownDuration = data.Duration;
            item.Fingerprint = data.Fingerprint;
            if (data.ThumbTime is { } time)
                item.SetManual(FolderThumbnails.ManualKeyOf(data.Fingerprint, time), time);
        }
        _folderUnavailable = result.Items == null;
        ApplyFolderItems(items, keepScroll && sameFolder, reveal);
        BuildFolderPath();
        // Desde la raíz de una unidad se sube a las unidades.
        FolderUpButton.IsEnabled = !FolderShowsDrives;
        if (FolderReveal.IsOpen && !FolderShowsDrives)
            WatchFolder(_folderPath);
        else
            StopWatchingFolder();
        if (_folderFocusPending && _folderItems.Count > 0)
            FocusFolderList();
    }

    // La última carpeta vista (para abrir la app sin vídeo) y la lista de recientes del desplegable de la ruta.
    private void RememberFolder(string folder)
    {
        var s = _store.Settings;
        var changed = s.FolderLast != folder;
        s.FolderLast = folder;
        if (s.FolderRecent.Count == 0 || !DataStore.SamePath(s.FolderRecent[0], folder))
        {
            s.FolderRecent.RemoveAll(f => DataStore.SamePath(f, folder));
            s.FolderRecent.Insert(0, folder);
            // Una más: la de ahora no sale en el desplegable.
            if (s.FolderRecent.Count > MaxRecentFolders + 1)
                s.FolderRecent.RemoveRange(MaxRecentFolders + 1, s.FolderRecent.Count - MaxRecentFolders - 1);
            changed = true;
        }
        if (changed)
            _store.SaveSettings();
    }

    /// <summary>
    /// Pone las tarjetas nuevas. Las de vídeos que ya estaban (misma clave) se reutilizan, con su miniatura; si no
    /// cambió nada, no se toca la lista. Con "keepScroll", el desplazamiento se queda donde estaba.
    /// </summary>
    private void ApplyFolderItems(List<FolderItem> items, bool keepScroll, string? reveal)
    {
        var old = new Dictionary<string, FolderItem>(StringComparer.Ordinal);
        foreach (var item in _folderAll)
            if (item.Key != null)
                old.TryAdd(item.Key, item);
        for (var i = 0; i < items.Count; i++)
            if (items[i].Key is { } key && old.TryGetValue(key, out var same) && string.Equals(same.Path, items[i].Path, StringComparison.OrdinalIgnoreCase))
            {
                // La de antes, con lo nuevo de la biblioteca.
                same.Bookmarks = items[i].Bookmarks;
                if (!same.IsCurrent)
                    same.Progress = items[i].Progress;
                same.Fingerprint = items[i].Fingerprint ?? same.Fingerprint;
                same.SetManual(items[i].ManualKey, items[i].ManualTime);
                items[i] = same;
            }
        foreach (var item in items)
            if (item.ThumbKey is { } key && item.Info == null && _folderThumbs.InfoOf(key) is { } info)
            {
                item.Info = info;
                _folderThumbs.Seen(key);
            }
        var unchanged = keepScroll && items.Count == _folderAll.Count && items.Select((it, i) => ReferenceEquals(it, _folderAll[i])
            || it.IsFolder && _folderAll[i].IsFolder && it.Path == _folderAll[i].Path).All(x => x);
        if (!unchanged)
        {
            _folderListings++;
            EndFolderPeek();
            var scroller = FindScrollViewer(FolderList);
            var offset = scroller?.HorizontalOffset ?? 0;
            var focused = FolderList.IsKeyboardFocusWithin;
            var selected = (FolderList.SelectedItem as FolderItem)?.Path;
            _folderAll = items;
            _folderItems = new ObservableCollection<FolderItem>(items.Where(FolderMatches));
            FolderList.ItemsSource = _folderItems;
            MarkFolderCurrent();
            FolderList.UpdateLayout();
            scroller = FindScrollViewer(FolderList);
            if (keepScroll)
                scroller?.ScrollToHorizontalOffset(offset);
            else
                scroller?.ScrollToHorizontalOffset(0);
            var revealed = reveal != null && reveal != FolderListing.DrivesPath ? Path.GetFullPath(reveal) : null;
            var target = revealed != null ? _folderItems.FirstOrDefault(i => string.Equals(Path.TrimEndingDirectorySeparator(i.Path),
                Path.TrimEndingDirectorySeparator(revealed), StringComparison.OrdinalIgnoreCase)) : null;
            if (target != null)
                FolderList.ScrollIntoView(target);
            if (selected != null && _folderItems.FirstOrDefault(i => i.Path == selected) is { } again)
                FolderList.SelectedItem = again;
            else if (target != null && focused)
                FolderList.SelectedItem = target;
            if (focused)
            {
                if (FolderList.SelectedItem is FolderItem keep)
                    FocusFolderItem(keep);
                else
                    FocusFolderList();
            }
        }
        else
        {
            MarkFolderCurrent();
        }
        UpdateFolderEmpty();
        QueueFolderWanted();
    }

    // «No hay vídeos», «No se puede abrir» o, buscando, «Nada coincide».
    private void UpdateFolderEmpty()
    {
        FolderEmpty.Text = _folderUnavailable ? S.FolderUnavailable : _folderFilter.Length > 0 && _folderAll.Count > 0 ? S.FolderNoMatches : S.FolderEmpty;
        FolderEmpty.Visibility = _folderItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshFolder()
    {
        if (_folderPath != null)
            NavigateFolder(_folderPath, keepScroll: true);
    }

    private void FolderUp()
    {
        if (_folderPath == null || FolderShowsDrives)
            return;
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_folderPath));
        var root = parent == null || string.Equals(Path.GetPathRoot(_folderPath), _folderPath, StringComparison.OrdinalIgnoreCase);
        // Como el Explorador: la carpeta de la que se viene queda a la vista. Desde la raíz, las unidades.
        NavigateFolder(root ? FolderListing.DrivesPath : parent!, reveal: _folderPath);
    }

    private void OnFolderUpClick(object sender, RoutedEventArgs e) => FolderUp();

    private void OnFolderBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = S.FolderBrowseTitle };
        if (_folderPath != null && !FolderShowsDrives && Directory.Exists(_folderPath))
            dialog.InitialDirectory = _folderPath;
        if (dialog.ShowDialog(this) == true)
            NavigateFolder(dialog.FolderName);
    }

    // ---- Vigilar la carpeta ----

    private void WatchFolder(string folder)
    {
        if (_folderWatcher != null && DataStore.SamePath(_folderWatcher.Path, folder))
            return;
        StopWatchingFolder();
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
            };
            void Changed() => Dispatcher.BeginInvoke(() =>
            {
                // Varios cambios seguidos (una copia, una grabación) se leen una vez por segundo como mucho.
                if (!_folderRelistTimer.IsEnabled)
                    _folderRelistTimer.Start();
            });
            watcher.Created += (_, _) => Changed();
            watcher.Deleted += (_, _) => Changed();
            watcher.Changed += (_, _) => Changed();
            watcher.Renamed += (_, _) => Changed();
            watcher.Error += (_, _) => Changed();
            watcher.EnableRaisingEvents = true;
            _folderWatcher = watcher;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Sin aviso de cambios (algunas unidades de red): F5 la vuelve a leer.
        }
    }

    private void StopWatchingFolder()
    {
        _folderWatcher?.Dispose();
        _folderWatcher = null;
        _folderRelistTimer.Stop();
    }

    // ---- Miniaturas ----

    private void QueueFolderWanted()
    {
        if (_folderWantedQueued)
            return;
        _folderWantedQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _folderWantedQueued = false;
            UpdateFolderWanted();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Pide las miniaturas que faltan: primero las tarjetas que se ven, luego una pantalla a cada lado. Las guardadas se
    /// leen de disco; las que quedan muy lejos se sueltan de memoria (se vuelven a leer al volver).
    /// </summary>
    private void UpdateFolderWanted()
    {
        if (!FolderReveal.IsOpen || _folderItems.Count == 0)
        {
            _folderThumbs.SetWanted([]);
            return;
        }
        var scroller = FindScrollViewer(FolderList);
        var card = (double)FolderList.Resources["FolderThumbWidth"] + FolderCardChrome;
        var offset = scroller?.HorizontalOffset ?? 0;
        var viewport = scroller is { ViewportWidth: > 0 } s ? s.ViewportWidth : FolderList.ActualWidth;
        var first = Math.Clamp((int)(offset / card), 0, _folderItems.Count - 1);
        var visible = Math.Max(1, (int)Math.Ceiling(viewport / card) + 1);
        var last = Math.Min(_folderItems.Count - 1, first + visible - 1);
        var order = new List<int>();
        for (var i = first; i <= last; i++)
            order.Add(i);
        for (var k = 1; k <= visible; k++)
        {
            if (last + k < _folderItems.Count)
                order.Add(last + k);
            if (first - k >= 0)
                order.Add(first - k);
        }
        var wanted = new List<FolderThumbJob>();
        foreach (var i in order)
        {
            var item = _folderItems[i];
            if (item.ThumbKey is not { } key || item.Thumb != null)
                continue;
            if (item.Info is { Failed: true })
                continue;
            if (item.Info != null || _folderThumbs.InfoOf(key) is { } known && (item.Info = known) != null)
                LoadFolderThumb(item);
            else
                wanted.Add(new FolderThumbJob(key, item.Path, item.ManualTime, Visible: i >= first && i <= last));
        }
        _folderThumbs.SetWanted(wanted);
        // Lejos (más de tres pantallas): fuera de memoria.
        var keepFrom = first - 3 * visible;
        var keepTo = last + 3 * visible;
        for (var i = 0; i < _folderItems.Count; i++)
            if ((i < keepFrom || i > keepTo) && _folderItems[i].Thumb != null)
                _folderItems[i].Thumb = null;
    }

    private async void LoadFolderThumb(FolderItem item)
    {
        if (item.ThumbKey is not { } key || !_folderLoading.Add(key))
            return;
        _folderThumbs.Seen(key);
        var image = await _folderThumbs.LoadAsync(key);
        _folderLoading.Remove(key);
        // Mientras tanto se pudo elegir otra miniatura (o volver a la automática).
        if (item.ThumbKey != key)
            return;
        if (image != null)
            item.Thumb = image;
        else
        {
            // Borrada a mano: se vuelve a hacer.
            item.Info = null;
            QueueFolderWanted();
        }
    }

    private void OnFolderThumbReady(string key, FolderThumbInfo info, ImageSource? image)
    {
        foreach (var item in _folderAll)
            if (item.ThumbKey == key)
            {
                item.Info = info;
                item.Thumb = image;
            }
    }

    // ---- Vistazo: el frame de cada punto al mover el ratón por una miniatura ----

    /// <summary>
    /// El ratón se mueve sobre la miniatura de un vídeo: se ve el frame de esa posición (uno de 10, del 5 % al 95 %), con
    /// su instante en una esquina y 10 segmentos abajo (el del ratón en azul). La primera vez se hacen (por delante de las
    /// miniaturas que falten) y van saliendo, llenando los segmentos; mientras falta el del ratón, su segmento sale
    /// apagado y se ve el más cercano ya hecho, con el instante de ese.
    /// </summary>
    private void UpdateFolderPeek(MouseEventArgs e)
    {
        var item = e.LeftButton == MouseButtonState.Pressed ? null : FolderItemAt(e.OriginalSource);
        var thumb = item is { IsFolder: false, Key: not null } && item.Info is not { Failed: true } ? ThumbBorderOf(e.OriginalSource) : null;
        if (item == null || thumb is not { ActualWidth: > 0 })
        {
            EndFolderPeek();
            return;
        }
        PeekFolderItem(item, Math.Clamp((int)(e.GetPosition(thumb).X / thumb.ActualWidth * FolderThumbnails.PeekFrames), 0, FolderThumbnails.PeekFrames - 1));
    }

    /// <summary>El vistazo de una tarjeta en el frame "index" (0–9): lo que hace mover el ratón por su miniatura.</summary>
    private void PeekFolderItem(FolderItem item, int index)
    {
        if (!ReferenceEquals(_peekItem, item))
        {
            EndFolderPeek();
            _peekItem = item;
            StartFolderPeek(item, index);
        }
        item.PeekIndex = index;
        _folderThumbs.PeekFocus(index);
        ShowFolderPeekFrame(item);
    }

    // El recuadro de la miniatura de la tarjeta (Tag "thumb" en la plantilla) bajo el ratón; null si está en el nombre.
    private static Border? ThumbBorderOf(object source)
    {
        for (var element = source as DependencyObject; element is not null and not ListBoxItem;
             element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is Border { Tag: "thumb" } border)
                return border;
        return null;
    }

    private void StartFolderPeek(FolderItem item, int index)
    {
        var key = item.Key!;
        _peekOrder.Remove(key);
        _peekOrder.Add(key);
        if (_peekFrames.TryGetValue(key, out var known))
        {
            // Ya pasó el ratón por ella: si quedó a medias (se pasó a otra tarjeta antes de acabar), se sigue.
            if (known.Any(f => f == null) && !_folderThumbs.HasPeek(key))
                _folderThumbs.RequestPeek(key, item.Path, index);
            return;
        }
        _peekFrames[key] = new ImageSource?[FolderThumbnails.PeekFrames];
        _peekTimes[key] = new double[FolderThumbnails.PeekFrames];
        // Los de los últimos 16 vídeos (unos 2 MB cada uno).
        while (_peekOrder.Count > 16)
        {
            _peekFrames.Remove(_peekOrder[0]);
            _peekTimes.Remove(_peekOrder[0]);
            _peekOrder.RemoveAt(0);
        }
        if (_folderThumbs.HasPeek(key))
            LoadFolderPeek(item, key);
        else
            _folderThumbs.RequestPeek(key, item.Path, index);
    }

    private async void LoadFolderPeek(FolderItem item, string key)
    {
        var loaded = await _folderThumbs.LoadPeekAsync(key);
        if (!_peekFrames.TryGetValue(key, out var kept) || !_peekTimes.TryGetValue(key, out var keptTimes))
            return;
        if (loaded is not var (frames, times))
        {
            // Borrado del disco: se vuelve a hacer si el ratón sigue ahí.
            if (ReferenceEquals(_peekItem, item))
                _folderThumbs.RequestPeek(key, item.Path, Math.Max(0, item.PeekIndex));
            return;
        }
        frames.CopyTo(kept, 0);
        times.CopyTo(keptTimes, 0);
        _folderThumbs.Seen(key);
        if (ReferenceEquals(_peekItem, item))
            ShowFolderPeekFrame(item);
    }

    private void OnFolderPeekFrame(string key, int index, ImageSource image, double time)
    {
        if (!_peekFrames.TryGetValue(key, out var frames) || !_peekTimes.TryGetValue(key, out var times))
            return;
        frames[index] = image;
        times[index] = time;
        if (_peekItem?.Key == key)
            ShowFolderPeekFrame(_peekItem);
    }

    private void ShowFolderPeekFrame(FolderItem item)
    {
        if (item.Key is not { } key || !_peekFrames.TryGetValue(key, out var frames) || !_peekTimes.TryGetValue(key, out var times)
            || item.PeekIndex < 0)
            return;
        var shown = -1;
        for (var d = 0; d < frames.Length && shown < 0; d++)
            shown = item.PeekIndex - d >= 0 && frames[item.PeekIndex - d] != null ? item.PeekIndex - d
                : item.PeekIndex + d < frames.Length && frames[item.PeekIndex + d] != null ? item.PeekIndex + d : -1;
        item.SetPeekReady([.. frames.Select(f => f != null)]);
        item.PeekImage = shown >= 0 ? frames[shown] : null;
        // En vídeos de menos de un minuto, con décimas: si no, frames de un mismo segundo saldrían con el mismo instante.
        var duration = item.Info?.Duration ?? 0;
        item.PeekTime = shown < 0 ? "" : duration is > 0 and < 60 ? TimeFormat.WithTenths(times[shown]) : TimeFormat.Format(times[shown], withMilliseconds: false);
    }

    private void EndFolderPeek()
    {
        if (_peekItem == null)
            return;
        _peekItem.PeekImage = null;
        _peekItem.PeekIndex = -1;
        _peekItem.PeekTime = "";
        _peekItem = null;
    }

    // ---- Miniatura elegida a mano ----

    /// <summary>
    /// "Usar este frame como miniatura del vídeo" en el menú de la imagen y, con una elegida, "Volver a la miniatura
    /// automática".
    /// </summary>
    private void AddVideoThumbnailItems(ItemsControl menu)
    {
        if (_current == null || _bookmarks?.Fingerprint is not { } fingerprint || _currentPath == null)
            return;
        var use = WithIcon(new MenuItem { Header = S.UseFrameAsVideoThumbnail }, "ThumbnailMenuIcon");
        use.Click += async (_, _) => await UseFrameAsVideoThumbnail();
        menu.Items.Add(use);
        if (_current.ThumbTime != null)
        {
            var reset = WithIcon(new MenuItem { Header = S.ResetVideoThumbnail }, "ThumbnailMenuIcon");
            reset.Click += (_, _) => ResetVideoThumbnail(fingerprint);
            menu.Items.Add(reset);
        }
    }

    /// <summary>
    /// El frame que se ve, como miniatura del vídeo en el explorador: de la caché de la GPU si está (al momento, con el
    /// color de la pantalla) o decodificado. Se recuerda por huella (sigue aunque se mueva o renombre el vídeo) y manda
    /// sobre la automática; la tira se pone al día al momento.
    /// </summary>
    private async Task<bool> UseFrameAsVideoThumbnail()
    {
        if (_current is not { } entry || _bookmarks?.Fingerprint is not { } fingerprint || _currentPath is not { } path)
            return false;
        var time = Zoom.Grid.Snap(_nav.CurrentTime);
        var image = _engine?.Thumbnail(time, FolderThumbnails.Width);
        image ??= await Task.Run(() =>
        {
            try
            {
                using var decoder = new Thumbnailer(path, threads: 2);
                return decoder.Grab(time, FolderThumbnails.Width, CancellationToken.None);
            }
            catch (Exception e) when (e is FFmpegException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });
        if (image is not { } frame || !ReferenceEquals(_current, entry))
            return false;
        var key = FolderThumbnails.ManualKeyOf(fingerprint, time);
        // Duración, resolución y fps: los de la automática si ya se sabían.
        var auto = AutoThumbInfo(path);
        var info = new FolderThumbInfo
        {
            Duration = auto?.Duration ?? _duration, Width = auto?.Width ?? 0, Height = auto?.Height ?? 0, Fps = auto?.Fps ?? Fps, Seen = DateTime.UtcNow,
        };
        if (_folderThumbs.Put(key, info, frame.Pixels, frame.Width, frame.Height) is not { } bitmap)
            return false;
        if (entry.ThumbTime is { } before && FolderThumbnails.ManualKeyOf(fingerprint, before) is var old && old != key)
            _folderThumbs.Forget(old);
        entry.ThumbTime = time;
        _store.SaveLibrary();
        foreach (var item in _folderAll)
            if (!item.IsFolder && DataStore.SamePath(item.Path, path))
            {
                item.Fingerprint = fingerprint;
                item.SetManual(key, time);
                item.Info = info;
                item.Thumb = bitmap;
            }
        ShowToast(S.VideoThumbnailSet);
        return true;
    }

    // Lo que se supo del vídeo al hacer su miniatura automática (null si aún no tiene).
    private FolderThumbInfo? AutoThumbInfo(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return _folderThumbs.InfoOf(FolderThumbnails.KeyOf(file.FullName, file.Length, file.LastWriteTimeUtc)) is { Failed: false } info ? info : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Vuelve a la miniatura automática del vídeo con esa huella (se borra la elegida).</summary>
    private void ResetVideoThumbnail(string fingerprint)
    {
        if (!_store.Library.Videos.TryGetValue(fingerprint, out var entry) || entry.ThumbTime is not { } time)
            return;
        _folderThumbs.Forget(FolderThumbnails.ManualKeyOf(fingerprint, time));
        entry.ThumbTime = null;
        _store.SaveLibrary();
        foreach (var item in _folderAll)
            if (item.Fingerprint == fingerprint)
                item.SetManual(null, null);
        QueueFolderWanted();
    }

    // ---- Tamaño de las miniaturas ----

    private void ApplyFolderThumbSize(double height)
    {
        height = Math.Round(Math.Clamp(height, MinFolderThumb, MaxFolderThumb));
        FolderList.Resources["FolderThumbHeight"] = height;
        FolderList.Resources["FolderThumbWidth"] = Math.Round(height * 16 / 9);
        _store.Settings.FolderThumbHeight = height;
        QueueFolderWanted();
    }

    // Que al vídeo le queden al menos 160 px.
    private double MaxFolderThumbHeight()
    {
        var chrome = FolderStrip.ActualHeight - _store.Settings.FolderThumbHeight;
        var room = WindowGrid.ActualHeight - ControlsHost.ActualHeight - 160 - chrome;
        return Math.Max(MinFolderThumb, Math.Min(MaxFolderThumb, room));
    }

    private void SetupFolderGrip()
    {
        double fromY = 0, fromHeight = 0;
        FolderGrip.DragStarted += (_, _) =>
        {
            fromY = Mouse.GetPosition(this).Y;
            fromHeight = _store.Settings.FolderThumbHeight;
        };
        FolderGrip.DragDelta += (_, _) =>
            ApplyFolderThumbSize(Math.Min(fromHeight + Mouse.GetPosition(this).Y - fromY, MaxFolderThumbHeight()));
        FolderGrip.DragCompleted += (_, _) => _store.SaveSettings();
        FolderGrip.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2)
                return;
            ApplyFolderThumbSize(Settings.DefaultFolderThumbHeight);
            _store.SaveSettings();
            e.Handled = true;
        };
    }

    // Rueda: desplaza las tarjetas (una por muesca); con Ctrl, cambia su tamaño.
    private void OnFolderWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        EndFolderPeek();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            var height = _store.Settings.FolderThumbHeight * Math.Pow(2, e.Delta / 120.0 / 4);
            ApplyFolderThumbSize(Math.Min(height, Math.Max(_store.Settings.FolderThumbHeight, MaxFolderThumbHeight())));
            _folderSizeSave.Stop();
            _folderSizeSave.Start();
            return;
        }
        if (FindScrollViewer(FolderList) is { } scroller)
        {
            var card = (double)FolderList.Resources["FolderThumbWidth"] + FolderCardChrome;
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta / 120.0 * card);
        }
    }

    // ---- La ruta, las unidades y las recientes, y el orden ----

    private void BuildFolderPath()
    {
        FolderPathPanel.Children.Clear();
        if (_folderPath == null)
            return;
        if (FolderShowsDrives)
        {
            FolderPathPanel.Children.Add(new TextBlock
            {
                Text = S.FolderDrives, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Fg"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 5, 0),
            });
            return;
        }
        var parts = new List<DirectoryInfo>();
        for (var dir = new DirectoryInfo(_folderPath); dir != null; dir = dir.Parent)
            parts.Insert(0, dir);
        var muted = (Brush)FindResource("FgMuted");
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (i > 0)
                FolderPathPanel.Children.Add(new TextBlock { Text = "›", Foreground = muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 1, 1) });
            var name = i == 0 ? Path.TrimEndingDirectorySeparator(part.FullName) : part.Name;
            var button = new Button
            {
                Style = (Style)FindResource("ToolButton"), FontSize = 12.5, Padding = new Thickness(5, 2, 5, 2), Content = name,
                FontWeight = i == parts.Count - 1 ? FontWeights.SemiBold : FontWeights.Normal, ToolTip = part.FullName,
            };
            var target = part.FullName;
            button.Click += (_, _) => NavigateFolder(target, reveal: _folderPath);
            FolderPathPanel.Children.Add(button);
        }
        Dispatcher.BeginInvoke(FitFolderPath, DispatcherPriority.Loaded);
    }

    // Si la ruta no cabe, se quitan carpetas por la izquierda (queda «…» delante).
    private void FitFolderPath()
    {
        var children = FolderPathPanel.Children.OfType<FrameworkElement>().ToList();
        if (children.Count == 0 || FolderPathHost.ActualWidth <= 0)
            return;
        foreach (var child in children)
            child.Visibility = Visibility.Visible;
        if (children[0] is TextBlock { Tag: "more" } more)
            FolderPathPanel.Children.Remove(more);
        children = FolderPathPanel.Children.OfType<FrameworkElement>().ToList();
        var ellipsis = new TextBlock { Text = "…", Tag = "more", Foreground = (Brush)FindResource("FgMuted"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
        double Width()
        {
            FolderPathPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return FolderPathPanel.DesiredSize.Width;
        }
        var hidden = 0;
        // De dos en dos (una carpeta y su «›»), dejando siempre la última.
        while (Width() > FolderPathHost.ActualWidth && hidden + 2 < children.Count)
        {
            if (hidden == 0)
                FolderPathPanel.Children.Insert(0, ellipsis);
            children[hidden].Visibility = Visibility.Collapsed;
            children[hidden + 1].Visibility = Visibility.Collapsed;
            hidden += 2;
        }
    }

    /// <summary>
    /// Para el desplegable de la ruta: las unidades (nombre y letra) y las carpetas recientes que siguen existiendo, la
    /// última arriba y sin la de ahora; las que ya no existen se quitan de la lista. Todo fuera del hilo de la interfaz y
    /// con tiempo límite (una unidad de red desconectada puede tardar en contestar).
    /// </summary>
    private async Task<(List<FolderItem> Drives, List<string> Recent)> FolderPlacesAsync()
    {
        var recent = _store.Settings.FolderRecent.ToList();
        var (drives, exists) = await Task.Run(() =>
        {
            var found = FolderListing.Drives(TimeSpan.FromSeconds(1));
            var checks = recent.Select(folder => Task.Run(() => Directory.Exists(folder))).ToArray();
            Task.WaitAll(checks, TimeSpan.FromSeconds(1));
            // Las que no contestan a tiempo (de red) se quedan, por si vuelven.
            return (found, checks.Select(c => !c.IsCompleted || c.Result).ToArray());
        });
        var gone = recent.Where((_, i) => !exists[i]).ToList();
        if (gone.Count > 0)
        {
            _store.Settings.FolderRecent.RemoveAll(gone.Contains);
            _store.SaveSettings();
        }
        var current = _folderPath;
        var shown = recent.Where((folder, i) => exists[i] && (current == null || !SameFolder(folder, current))).Take(MaxRecentFolders).ToList();
        return (drives, shown);
    }

    private async void OnFolderPlacesClick(object sender, RoutedEventArgs e)
    {
        var (drives, recent) = await FolderPlacesAsync();
        var menu = new ContextMenu { PlacementTarget = FolderPlacesButton, Placement = PlacementMode.Bottom };
        foreach (var drive in drives)
        {
            // «_» doble: si no, el menú lo toma por la tecla de acceso (SSD_Extra saldría «SSDExtra»).
            var item = new MenuItem { Header = drive.Name.Replace("_", "__") };
            MenuIcon.SetGlyph(item, new TextBlock { Text = drive.Glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Foreground = (Brush)FindResource("Fg") });
            var path = drive.Path;
            item.Click += (_, _) => NavigateFolder(path);
            menu.Items.Add(item);
        }
        if (recent.Count > 0)
        {
            var separator = new Separator();
            if (menu.Items.Count > 0)
                menu.Items.Add(separator);
            var title = new MenuItem { Header = S.FolderRecent, IsEnabled = false };
            menu.Items.Add(title);
            var items = new List<MenuItem>();
            var clear = WithIcon(new MenuItem { Header = S.FolderRecentClear }, "ClearHistoryMenuIcon");
            // Quitar una: con su × (sale al pasar por ella) o con Supr. Sin la última, fuera también el título y «Borrar».
            void Remove(MenuItem item)
            {
                RemoveRecentFolder((string)item.Tag);
                var index = menu.Items.IndexOf(item);
                menu.Items.Remove(item);
                items.Remove(item);
                if (items.Count == 0)
                {
                    foreach (var other in new object[] { separator, title, clear })
                        menu.Items.Remove(other);
                    if (menu.Items.Count == 0)
                        menu.IsOpen = false;
                }
                else
                    // El teclado, al de debajo (o al de arriba si era el último).
                    items[Math.Min(Math.Max(0, index - menu.Items.IndexOf(items[0])), items.Count - 1)].Focus();
            }
            foreach (var folder in recent)
            {
                var remove = new Button
                {
                    Content = "\uE711", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 10, Padding = new Thickness(5, 3, 5, 3),
                    Style = (Style)FindResource("ToolButton"), ToolTip = S.FolderRecentRemove, Margin = new Thickness(12, -2, -8, -2),
                    Visibility = Visibility.Hidden, Tag = "remove",
                };
                var header = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(remove, Dock.Right);
                header.Children.Add(remove);
                header.Children.Add(new TextBlock { Text = folder, VerticalAlignment = VerticalAlignment.Center });
                var item = WithIcon(new MenuItem { Header = header, Tag = folder, StaysOpenOnClick = false }, "FolderMenuIcon");
                System.ComponentModel.DependencyPropertyDescriptor.FromProperty(MenuItem.IsHighlightedProperty, typeof(MenuItem))
                    .AddValueChanged(item, (_, _) => remove.Visibility = item.IsHighlighted ? Visibility.Visible : Visibility.Hidden);
                // La × no abre la carpeta: se la queda el botón (el clic no llega al elemento del menú).
                remove.PreviewMouseLeftButtonDown += (_, e) => e.Handled = true;
                remove.PreviewMouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    Remove(item);
                };
                item.Click += (_, _) => NavigateFolder(folder);
                items.Add(item);
                menu.Items.Add(item);
            }
            clear.Click += (_, _) =>
            {
                _store.Settings.FolderRecent.Clear();
                _store.SaveSettings();
            };
            menu.Items.Add(new Separator());
            menu.Items.Add(clear);
            menu.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Delete && items.FirstOrDefault(i => i.IsHighlighted || i.IsKeyboardFocusWithin) is { } highlighted)
                {
                    e.Handled = true;
                    Remove(highlighted);
                }
            };
        }
        menu.IsOpen = true;
    }

    private void RemoveRecentFolder(string folder)
    {
        _store.Settings.FolderRecent.RemoveAll(f => SameFolder(f, folder));
        _store.SaveSettings();
    }

    private void UpdateFolderSortText()
    {
        var s = _store.Settings;
        var name = s.FolderSort switch
        {
            FolderListing.SortName => S.FolderSortName,
            FolderListing.SortSize => S.FolderSortSize,
            _ => S.FolderSortDate,
        };
        FolderSortText.Text = $"{name} {(s.FolderSortDescending ? "↓" : "↑")}";
    }

    private void OnFolderSortClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FolderSortButton, Placement = PlacementMode.Bottom };
        var s = _store.Settings;
        foreach (var (key, header) in new[] { (FolderListing.SortDate, S.FolderSortDate), (FolderListing.SortName, S.FolderSortName), (FolderListing.SortSize, S.FolderSortSize) })
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = s.FolderSort == key };
            item.Click += (_, _) => SetFolderSort(key, s.FolderSortDescending);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        foreach (var (descending, header) in new[] { (false, S.FolderSortAscending), (true, S.FolderSortDescending) })
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = s.FolderSortDescending == descending };
            item.Click += (_, _) => SetFolderSort(s.FolderSort, descending);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SetFolderSort(string sort, bool descending)
    {
        _store.Settings.FolderSort = sort;
        _store.Settings.FolderSortDescending = descending;
        _store.SaveSettings();
        UpdateFolderSortText();
        if (_folderPath != null)
            NavigateFolder(_folderPath, reveal: (FolderList.SelectedItem as FolderItem)?.Path ?? _currentPath);
    }

    // ---- Buscador de la carpeta ----

    private bool FolderMatches(FolderItem item) => _folderFilter.Length == 0 || Fold(item.Name).Contains(_folderFilter, StringComparison.Ordinal);

    private void OnFolderSearchChanged(object sender, TextChangedEventArgs e)
    {
        var filter = Fold(FolderSearch.Text.Trim());
        if (filter == _folderFilter)
            return;
        _folderFilter = filter;
        // Al momento, sin volver a leer la carpeta.
        EndFolderPeek();
        _folderItems = new ObservableCollection<FolderItem>(_folderAll.Where(FolderMatches));
        FolderList.ItemsSource = _folderItems;
        FindScrollViewer(FolderList)?.ScrollToHorizontalOffset(0);
        UpdateFolderEmpty();
        QueueFolderWanted();
    }

    // Al cambiar de carpeta (antes de poner sus tarjetas).
    private void ClearFolderFilter()
    {
        _folderFilter = "";
        FolderSearch.Text = "";
    }

    /// <summary>Ctrl + F con el teclado en la tira: al buscador.</summary>
    private void FocusFolderSearch()
    {
        FolderSearch.Focus();
        FolderSearch.SelectAll();
    }

    // ↓ (o → al final del texto) baja a las tarjetas, Intro abre la primera, Esc vacía el cuadro y, vacío, vuelve al vídeo.
    private void OnFolderSearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
            case Key.Right when FolderSearch.CaretIndex == FolderSearch.Text.Length && FolderSearch.SelectionLength == 0:
                if (_folderItems.Count == 0)
                    return;
                FocusFolderItem(_folderItems[0]);
                break;
            case Key.Enter:
                if (_folderItems.Count == 0)
                    return;
                // Una carpeta: se entra y el teclado sigue en la tira; un vídeo, se abre y el teclado vuelve a él.
                ActivateFolderItem(_folderItems[0], keepKeyboard: _folderItems[0].IsFolder);
                break;
            case Key.Escape:
                if (FolderSearch.Text.Length > 0)
                    FolderSearch.Text = "";
                else
                    ReturnFocusToVideo();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ---- Ratón y teclado en las tarjetas ----

    private FolderItem? FolderItemAt(object source) =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(FolderList, element) is ListBoxItem { DataContext: FolderItem item } ? item : null;

    private void OnFolderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_folderPan != null)
        {
            e.Handled = true;
            return;
        }
        if (FolderItemAt(e.OriginalSource) is not { } item)
            return;
        // La tarjeta no se lleva el teclado al pulsarla: se abre al soltar (o se arrastra).
        _folderHadKeyboard = FolderList.IsKeyboardFocusWithin;
        _folderPress = item;
        _folderPressAt = e.GetPosition(FolderList);
        if (_folderHadKeyboard)
            FolderList.SelectedItem = item;
        e.Handled = true;
    }

    private void OnFolderMouseMove(object sender, MouseEventArgs e)
    {
        if (_folderPan is { } pan)
        {
            // Lo pulsado sigue bajo el cursor, como en la barra de zoom y en la imagen ampliada.
            pan.Scroller.ScrollToHorizontalOffset(pan.Offset - (e.GetPosition(FolderList).X - pan.X));
            e.Handled = true;
            return;
        }
        UpdateFolderPeek(e);
        if (_folderPress is not { IsFolder: false } item || e.LeftButton != MouseButtonState.Pressed)
            return;
        var at = e.GetPosition(FolderList);
        if (Math.Abs(at.X - _folderPressAt.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(at.Y - _folderPressAt.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        // Como un archivo arrastrado desde el Explorador: sobre la imagen, «Abrir» o «Comparar»; fuera de la app, se copia.
        _folderPress = null;
        _folderDragging = true;
        try
        {
            DragDrop.DoDragDrop(FolderList, new DataObject(DataFormats.FileDrop, new[] { item.Path }), DragDropEffects.Copy);
        }
        finally
        {
            _folderDragging = false;
        }
    }

    private void OnFolderMouseUp(object sender, MouseButtonEventArgs e)
    {
        var pressed = _folderPress;
        _folderPress = null;
        if (pressed == null || FolderItemAt(e.OriginalSource) != pressed)
            return;
        e.Handled = true;
        ActivateFolderItem(pressed, keepKeyboard: _folderHadKeyboard && pressed.IsFolder);
    }

    // Arrastrar con el botón central desplaza las tarjetas (no abre, no selecciona, no cambia la velocidad). No empieza
    // mientras se pulsa una tarjeta o se arrastra un archivo con el izquierdo.
    private (double X, double Offset, ScrollViewer Scroller)? _folderPan;

    private void OnFolderMiddleDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
            return;
        e.Handled = true;
        if (_folderPan != null || _folderPress != null || _folderDragging || e.LeftButton == MouseButtonState.Pressed
            || FindScrollViewer(FolderList) is not { } scroller)
            return;
        EndFolderPeek();
        _folderPan = (e.GetPosition(FolderList).X, scroller.HorizontalOffset, scroller);
        FolderList.Cursor = Cursors.ScrollWE;
        FolderList.CaptureMouse();
    }

    private void OnFolderMiddleUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
            return;
        e.Handled = true;
        if (_folderPan != null)
            FolderList.ReleaseMouseCapture();
        EndFolderPan();
    }

    private void EndFolderPan()
    {
        if (_folderPan == null)
            return;
        _folderPan = null;
        FolderList.ClearValue(CursorProperty);
        if (FolderList.IsMouseCaptured)
            FolderList.ReleaseMouseCapture();
    }

    /// <summary>Abre una tarjeta: entra en la carpeta o abre el vídeo (el abierto, nada). Sin "keepKeyboard", el teclado vuelve al vídeo.</summary>
    private void ActivateFolderItem(FolderItem item, bool keepKeyboard)
    {
        if (item.IsFolder)
        {
            if (keepKeyboard)
                _folderFocusPending = true;
            else
                ReturnFocusToVideo();
            NavigateFolder(item.Path);
            return;
        }
        if (!keepKeyboard)
            ReturnFocusToVideo();
        if (item.IsCurrent)
            return;
        OpenByHand(item.Path);
        if (keepKeyboard)
            FocusFolderItem(item);
    }

    private void OnFolderListKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var alt = Keyboard.Modifiers == ModifierKeys.Alt;
        switch (key)
        {
            case Key.Enter when FolderList.SelectedItem is FolderItem item:
                ActivateFolderItem(item, keepKeyboard: true);
                break;
            case Key.Escape:
                ReturnFocusToVideo();
                break;
            case Key.Back:
            case Key.Up when alt:
                FolderUp();
                _folderFocusPending = true;
                break;
            case Key.F5:
                RefreshFolder();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // Teclas que son de la tira mientras tiene el teclado (OnPreviewKeyDown no las usa para el vídeo).
    private bool FolderOwnsKey(Key key) =>
        FolderList.IsKeyboardFocusWithin && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
        && (key is Key.Left or Key.Right or Key.Home or Key.End or Key.Enter or Key.Escape or Key.Back or Key.F5
            || key == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt);

    // ---- Menú de una tarjeta ----

    private void OnFolderRightClick(object sender, MouseButtonEventArgs e)
    {
        if (FolderItemAt(e.OriginalSource) is not { } item)
            return;
        e.Handled = true;
        ShowFolderItemMenu(item);
    }

    /// <summary>
    /// Clic derecho en una tarjeta: comparar, copiar el archivo, mostrarlo en el Explorador y, con una miniatura elegida
    /// a mano, volver a la automática (carpetas y unidades: abrir y mostrar).
    /// </summary>
    private void ShowFolderItemMenu(FolderItem item)
    {
        var menu = MenuAtCursor();
        if (item.IsFolder)
        {
            var open = new MenuItem { Header = S.Open };
            open.Click += (_, _) => ActivateFolderItem(item, keepKeyboard: false);
            menu.Items.Add(open);
            var reveal = WithIcon(new MenuItem { Header = S.FolderShowInExplorer }, "FolderMenuIcon");
            reveal.Click += (_, _) => RevealInExplorer(item.Path);
            menu.Items.Add(reveal);
        }
        else
        {
            if (_currentPath != null)
            {
                var compare = WithIcon(new MenuItem { Header = S.CompareWithThisFile }, "CompareMenuIcon");
                compare.Click += (_, _) => OpenCompare(item.Path, 0);
                menu.Items.Add(compare);
            }
            var copy = new MenuItem { Header = S.Copy };
            copy.Click += (_, _) =>
            {
                if (CopyToClipboard(item.Path))
                    ShowToast(S.CopiedForFolder);
            };
            menu.Items.Add(copy);
            var reveal = WithIcon(new MenuItem { Header = S.ShowVideoInExplorer }, "FolderMenuIcon");
            reveal.Click += (_, _) => RevealInExplorer(item.Path);
            menu.Items.Add(reveal);
            if (item.ManualKey != null && item.Fingerprint is { } fingerprint)
            {
                var reset = WithIcon(new MenuItem { Header = S.ResetVideoThumbnail }, "ThumbnailMenuIcon");
                reset.Click += (_, _) => ResetVideoThumbnail(fingerprint);
                menu.Items.Add(reset);
            }
        }
        menu.IsOpen = true;
    }

    // ---- Vídeo anterior / siguiente de la carpeta (Ctrl + Re Pág / Av Pág) ----

    /// <summary>
    /// El vídeo de la izquierda (-1) o de la derecha (1) del abierto en su carpeta, con el orden elegido (aunque la tira
    /// esté cerrada, en otra carpeta o filtrada por el buscador). Al llegar al final no da la vuelta: lo avisa.
    /// </summary>
    private async void OpenAdjacentVideo(int direction)
    {
        if (_currentPath == null || Path.GetDirectoryName(Path.GetFullPath(_currentPath)) is not { } folder)
            return;
        var current = Path.GetFullPath(_currentPath);
        List<FolderItem> items;
        if (FolderReveal.IsOpen && _folderPath != null && SameFolder(folder, _folderPath))
            items = [.. _folderAll];
        else
        {
            var (sort, descending) = (_store.Settings.FolderSort, _store.Settings.FolderSortDescending);
            try
            {
                items = await Task.Run(() => FolderListing.List(folder, sort, descending, (_, _, _) => ""));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return;
            }
        }
        if (_currentPath == null || !string.Equals(Path.GetFullPath(_currentPath), current, StringComparison.OrdinalIgnoreCase))
            return;
        var videos = items.Where(i => !i.IsFolder).ToList();
        var index = videos.FindIndex(v => string.Equals(v.Path, current, StringComparison.OrdinalIgnoreCase));
        var next = index + direction;
        if (index < 0 || next < 0 || next >= videos.Count)
        {
            ShowToast(S.FolderNoMoreVideos);
            return;
        }
        OpenByHand(videos[next].Path);
    }
}
