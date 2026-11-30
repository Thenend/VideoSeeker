using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using VideoSeeker.App.Data;

namespace VideoSeeker.App;

/// <summary>
/// Valoración en la Microsoft Store: instalada desde ella, el quinto día distinto en que se abre un vídeo sale una vez
/// el cuadro de valoración de la Store (<see cref="StoreRating"/>), unos segundos después de abrirlo. Si la ventana no
/// está delante o hay algo a medias (pantalla completa, otra ventana de la app, un arrastre), espera al siguiente
/// vídeo. Visto el cuadro (valore o no), no vuelve a salir; si la Store no pudo enseñarlo, se reintenta otro día, hasta
/// tres veces. La versión portable no lo pide nunca.
/// </summary>
public partial class MainWindow
{
    private const int RatingAfterDays = 5, RatingMaxAttempts = 3;
    private static readonly TimeSpan RatingDelay = TimeSpan.FromSeconds(5);
    // Ya se va a pedir (o se pidió) en esta sesión.
    private bool _ratingPending;

    /// <summary>Al cargar un vídeo: cuenta el día de uso y, si toca, pide la valoración.</summary>
    private void NoteUseForRating()
    {
        if (!Packaged.IsPackaged || Environment.GetEnvironmentVariable("VIDEOSEEKER_SELFTEST") != null)
            return;
        var state = _store.Settings.StoreRating ??= new StoreRatingState();
        if (state.Asked != null || state.Attempts >= RatingMaxAttempts)
            return;
        var today = DateTime.Today;
        if (state.LastDay != today)
        {
            state.Days++;
            state.LastDay = today;
            _store.SaveSettings();
        }
        if (state.Days < RatingAfterDays || _ratingPending)
            return;
        _ratingPending = true;
        var timer = new DispatcherTimer { Interval = RatingDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _ = AskForRating(state);
        };
        timer.Start();
    }

    private async Task AskForRating(StoreRatingState state)
    {
        if (!IsActive || _beforeFullscreen != null || OwnedWindows.Count > 0
            || Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed)
        {
            _ratingPending = false;
            return;
        }
        // Se apunta antes: si la llamada tumbara la app (sin identidad de paquete, Windows lo hace), no se repite siempre.
        state.Attempts++;
        _store.SaveSettings();
        var (outcome, error) = await StoreRating.RequestAsync(new WindowInteropHelper(this).Handle);
        LogStartup($"valoración en la Store: {outcome}{(error != 0 ? $" (0x{error:X8})" : "")}");
        if (outcome is StoreRating.Outcome.Succeeded or StoreRating.Outcome.CanceledByUser)
        {
            state.Asked = DateTime.Now;
            _store.SaveSettings();
        }
    }
}
