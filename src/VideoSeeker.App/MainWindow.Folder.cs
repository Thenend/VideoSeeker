using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VideoSeeker.App.Data;

namespace VideoSeeker.App;

/// <summary>
/// Explorador de carpetas: una tira arriba, a todo el ancho (Ctrl + E o el botón junto a «Abrir vídeo»), con las
/// subcarpetas y los vídeos de una carpeta, cada vídeo con una miniatura representativa (<see cref="FolderThumbnails"/>).
/// Enseña la carpeta del vídeo abierto y la sigue cuando se abre otro por cualquier camino. Un clic en un vídeo lo abre
/// como a mano (donde se dejó, al historial, el panel a «Este vídeo») y el teclado vuelve al vídeo; con la tira teniendo
/// el teclado (Ctrl + E): ← → Inicio Fin, Intro abre sin soltarlo, Esc o un clic fuera lo devuelven. Ctrl + Re Pág /
/// Av Pág, el vídeo anterior / siguiente de la carpeta en el mismo orden (también con la tira cerrada).
/// </summary>
public partial class MainWindow
{
    private const double MinFolderThumb = 54, MaxFolderThumb = 270;
    // Lo que añade cada tarjeta a su miniatura a lo ancho: borde (2 + 2), relleno (3 + 3) y separación (4).
    private const double FolderCardChrome = 14;

    private FolderThumbnails _folderThumbs = null!;
    private ObservableCollection<FolderItem> _folderItems = [];
    /// <summary>La carpeta que enseña la tira (null hasta abrirla por primera vez).</summary>
    private string? _folderPath;
    // El vídeo abierto cambió de carpeta con la tira cerrada: al abrirla, va a la suya.
    private bool _folderFollowPending;
    private int _folderGeneration;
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

    /// <summary>Para la autoprueba: cuántas veces se rehízo la lista y se recolocó el desplazamiento.</summary>
    private int _folderListings;

    private void InitFolder()
    {
        _folderThumbs = new FolderThumbnails(_store.Folder, _ffmpegReady, Dispatcher);
        _folderThumbs.Ready += OnFolderThumbReady;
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
        FolderList.SizeChanged += (_, _) => QueueFolderWanted();
        FolderPathHost.SizeChanged += (_, _) => FitFolderPath();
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
        if (FolderReveal.IsOpen && FolderList.IsKeyboardFocusWithin)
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
            NavigateFolder(target, reveal: _currentPath, keepScroll: _folderPath != null && DataStore.SamePath(target, _folderPath));
        }
        else if (!open && was)
        {
            if (FolderList.IsKeyboardFocusWithin)
                ReturnFocusToVideo();
            _folderThumbs.SetWanted([]);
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
        var target = FolderList.SelectedItem as FolderItem ?? _folderItems.FirstOrDefault(i => i.IsCurrent) ?? _folderItems[0];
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
        var same = _folderPath != null && DataStore.SamePath(folder, _folderPath);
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
        foreach (var item in _folderItems)
        {
            var isCurrent = !item.IsFolder && current != null && string.Equals(item.Path, current, StringComparison.OrdinalIgnoreCase);
            item.IsCurrent = isCurrent;
            var isB = !item.IsFolder && b != null && string.Equals(item.Path, b, StringComparison.OrdinalIgnoreCase);
            item.Letter = b == null ? null : isCurrent && isB ? "A B" : isCurrent ? "A" : isB ? "B" : null;
            if (isCurrent)
            {
                shown = item;
                if (_current != null)
                    item.Progress = _duration > 0 ? Math.Clamp(_position / _duration, 0, 1) : item.Progress;
                if (_bookmarks != null)
                    item.Bookmarks = _bookmarks.Items.Count;
            }
        }
        if (scroll && shown != null)
            FolderList.ScrollIntoView(shown);
    }

    // Lo que cambia del vídeo abierto mientras se ve: sus bookmarks y hasta dónde se vio.
    private void UpdateFolderCurrentCard()
    {
        if (!FolderReveal.IsOpen)
            return;
        foreach (var item in _folderItems)
            if (item.IsCurrent)
            {
                if (_bookmarks != null)
                    item.Bookmarks = _bookmarks.Items.Count;
                if (_duration > 0)
                    item.Progress = Math.Clamp(_position / _duration, 0, 1);
            }
    }

    // ---- Leer una carpeta ----

    /// <summary>
    /// Va a una carpeta (si ya no está, a la primera de arriba que exista, con aviso) y la lee en segundo plano. Con
    /// "reveal", ese archivo o carpeta queda a la vista; con "keepScroll" (la misma carpeta, releída), donde se estaba.
    /// </summary>
    private async void NavigateFolder(string folder, string? reveal = null, bool keepScroll = false)
    {
        var generation = ++_folderGeneration;
        var sort = _store.Settings.FolderSort;
        var descending = _store.Settings.FolderSortDescending;
        // Lo que ya se sabe de cada vídeo (biblioteca: huella, hasta dónde se vio y duración): copia para leerla fuera.
        var known = _store.Library.Videos.Select(v => (Key: v.Key, v.Value.Path, v.Value.LastPosition, v.Value.Duration)).ToList();
        var collection = BookmarkCollections.PathOf(_store, _store.Settings.BookmarkCollection);
        var currentKey = _bookmarks?.Fingerprint;
        var result = await Task.Run(() =>
        {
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
            // Bookmarks y hasta dónde se vio: de la biblioteca, sin abrir los vídeos.
            var byPath = new Dictionary<string, (string Key, double Position, double Duration)>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in known)
                if (k.Path.Length > 0)
                    byPath[k.Path] = (k.Key, k.LastPosition, k.Duration);
            var counts = new Dictionary<FolderItem, (int Bookmarks, double Progress, double Duration)>();
            foreach (var item in items ?? [])
            {
                if (item.IsFolder || !byPath.TryGetValue(item.Path, out var entry))
                    continue;
                var count = 0;
                if (entry.Key != currentKey && DataStore.LoadFile<BookmarkFile>(Path.Combine(collection, entry.Key + ".json")) is { } file)
                    count = file.Bookmarks.Count;
                var progress = entry.Duration > 0 && entry.Position > 0 ? Math.Clamp(entry.Position / entry.Duration, 0, 1) : 0;
                counts[item] = (count, progress, entry.Duration);
            }
            return (Items: items, Shown: shown, Gone: gone, Counts: counts);
        });
        if (generation != _folderGeneration)
            return;
        if (result.Gone != null)
            ShowToast(S.FolderGone(Path.GetFileName(Path.TrimEndingDirectorySeparator(result.Gone)) is { Length: > 0 } name ? name : result.Gone));
        else if (result.Items == null)
            ShowToast(S.FolderUnavailable);
        var sameFolder = _folderPath != null && DataStore.SamePath(result.Shown, _folderPath);
        _folderPath = result.Shown;
        if (_store.Settings.FolderLast != result.Shown)
        {
            _store.Settings.FolderLast = result.Shown;
            _store.SaveSettings();
        }
        var items = result.Items ?? [];
        foreach (var (item, data) in result.Counts)
        {
            item.Bookmarks = data.Bookmarks;
            item.Progress = data.Progress;
            if (data.Duration > 0)
                item.KnownDuration = data.Duration;
        }
        ApplyFolderItems(items, keepScroll && sameFolder, reveal);
        BuildFolderPath();
        FolderUpButton.IsEnabled = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_folderPath)) != null
            && !Path.GetPathRoot(_folderPath)!.Equals(_folderPath, StringComparison.OrdinalIgnoreCase);
        FolderEmpty.Text = result.Items == null ? S.FolderUnavailable : S.FolderEmpty;
        FolderEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (FolderReveal.IsOpen)
            WatchFolder(_folderPath);
        if (_folderFocusPending && items.Count > 0)
            FocusFolderList();
    }

    /// <summary>
    /// Pone las tarjetas nuevas. Las de vídeos que ya estaban (misma clave) se reutilizan, con su miniatura; si no
    /// cambió nada, no se toca la lista. Con "keepScroll", el desplazamiento se queda donde estaba.
    /// </summary>
    private void ApplyFolderItems(List<FolderItem> items, bool keepScroll, string? reveal)
    {
        var old = new Dictionary<string, FolderItem>(StringComparer.Ordinal);
        foreach (var item in _folderItems)
            if (item.Key != null)
                old.TryAdd(item.Key, item);
        for (var i = 0; i < items.Count; i++)
            if (items[i].Key is { } key && old.TryGetValue(key, out var same) && string.Equals(same.Path, items[i].Path, StringComparison.OrdinalIgnoreCase))
            {
                // La de antes, con lo nuevo de la biblioteca.
                same.Bookmarks = items[i].Bookmarks;
                if (!same.IsCurrent)
                    same.Progress = items[i].Progress;
                items[i] = same;
            }
        foreach (var item in items)
            if (item.Key != null && item.Info == null && _folderThumbs.InfoOf(item.Key) is { } info)
            {
                item.Info = info;
                _folderThumbs.Seen(item.Key);
            }
        var unchanged = keepScroll && items.Count == _folderItems.Count && items.Select((it, i) => ReferenceEquals(it, _folderItems[i])
            || it.IsFolder && _folderItems[i].IsFolder && it.Path == _folderItems[i].Path).All(x => x);
        if (!unchanged)
        {
            _folderListings++;
            var scroller = FindScrollViewer(FolderList);
            var offset = scroller?.HorizontalOffset ?? 0;
            var focused = FolderList.IsKeyboardFocusWithin;
            var selected = (FolderList.SelectedItem as FolderItem)?.Path;
            _folderItems = new ObservableCollection<FolderItem>(items);
            FolderList.ItemsSource = _folderItems;
            MarkFolderCurrent();
            FolderList.UpdateLayout();
            scroller = FindScrollViewer(FolderList);
            if (keepScroll)
                scroller?.ScrollToHorizontalOffset(offset);
            else
                scroller?.ScrollToHorizontalOffset(0);
            var target = reveal != null ? _folderItems.FirstOrDefault(i => string.Equals(i.Path, Path.GetFullPath(reveal), StringComparison.OrdinalIgnoreCase)) : null;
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
        QueueFolderWanted();
    }

    private void RefreshFolder()
    {
        if (_folderPath != null)
            NavigateFolder(_folderPath, keepScroll: true);
    }

    private void FolderUp()
    {
        if (_folderPath == null || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_folderPath)) is not { } parent
            || string.Equals(Path.GetPathRoot(_folderPath), _folderPath, StringComparison.OrdinalIgnoreCase))
            return;
        // Como el Explorador: la carpeta de la que se viene queda a la vista.
        NavigateFolder(parent, reveal: _folderPath);
    }

    private void OnFolderUpClick(object sender, RoutedEventArgs e) => FolderUp();

    private void OnFolderBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = S.FolderBrowseTitle };
        if (_folderPath != null && Directory.Exists(_folderPath))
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
        var wanted = new List<(string Key, string Path)>();
        foreach (var i in order)
        {
            var item = _folderItems[i];
            if (item.Key is not { } key || item.Thumb != null)
                continue;
            if (item.Info is { Failed: true })
                continue;
            if (item.Info != null || _folderThumbs.InfoOf(key) is { } known && (item.Info = known) != null)
                LoadFolderThumb(item);
            else
                wanted.Add((key, item.Path));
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
        if (item.Key is not { } key || !_folderLoading.Add(key))
            return;
        _folderThumbs.Seen(key);
        var image = await _folderThumbs.LoadAsync(key);
        _folderLoading.Remove(key);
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
        foreach (var item in _folderItems)
            if (item.Key == key)
            {
                item.Info = info;
                item.Thumb = image;
            }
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

    // ---- La ruta y el orden ----

    private void BuildFolderPath()
    {
        FolderPathPanel.Children.Clear();
        if (_folderPath == null)
            return;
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

    // ---- Ratón y teclado en las tarjetas ----

    private FolderItem? FolderItemAt(object source) =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(FolderList, element) is ListBoxItem { DataContext: FolderItem item } ? item : null;

    private void OnFolderMouseDown(object sender, MouseButtonEventArgs e)
    {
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

    /// <summary>Clic derecho en una tarjeta: comparar, copiar el archivo y mostrarlo en el Explorador (carpetas: abrir y mostrar).</summary>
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
        }
        menu.IsOpen = true;
    }

    // ---- Vídeo anterior / siguiente de la carpeta (Ctrl + Re Pág / Av Pág) ----

    /// <summary>
    /// El vídeo de la izquierda (-1) o de la derecha (1) del abierto en su carpeta, con el orden elegido (aunque la tira
    /// esté cerrada o en otra carpeta). Al llegar al final no da la vuelta: lo avisa.
    /// </summary>
    private async void OpenAdjacentVideo(int direction)
    {
        if (_currentPath == null || Path.GetDirectoryName(Path.GetFullPath(_currentPath)) is not { } folder)
            return;
        var current = Path.GetFullPath(_currentPath);
        List<FolderItem> items;
        if (FolderReveal.IsOpen && _folderPath != null && DataStore.SamePath(folder, _folderPath))
            items = [.. _folderItems];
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
