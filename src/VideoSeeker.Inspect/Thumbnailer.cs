using FFmpeg.AutoGen;

namespace VideoSeeker.Inspect;

/// <summary>
/// Miniaturas de un vídeo: decodifica en CPU (sin tocar la GPU ni la caché del motor) el frame que se ve en
/// un instante y lo escala a un ancho fijo en BGRA. Abrir el archivo cuesta; se reutiliza para varias.
/// No es thread-safe.
/// </summary>
public sealed unsafe class Thumbnailer : IDisposable
{
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private AVFrame* _frame, _kept, _ahead;
    private AVPacket* _packet;
    private SwsContext* _sws;
    private readonly int _stream;
    private readonly AVRational _timeBase;
    private readonly double _startOffset;
    private readonly double _frameDuration;
    // Modo seguido (Grab con "sequential"): el decodificador se quedó justo después del instante pedido, con el primer
    // frame que ya pasaba de él guardado en _ahead. Un instante poco más adelante se saca siguiendo, sin buscar desde
    // un keyframe. NaN si no se puede seguir (otra búsqueda, cancelada, final del archivo).
    private double _lastTarget = double.NaN;
    private bool _aheadValid, _eof;
    // Hasta cuánto más adelante sale a cuenta seguir decodificando en vez de buscar (que vuelve a un keyframe).
    private const double ContinueWithin = 2.0;
    private double[]? _keyframes;
    private int _indexEntries = -1;

    public string Path { get; }
    /// <summary>Duración del contenedor en segundos (0 si no la dice).</summary>
    public double Duration { get; }
    /// <summary>Tamaño de la imagen (en píxeles del archivo) y frames por segundo (0 si no se saben).</summary>
    public int VideoWidth { get; }
    public int VideoHeight { get; }
    public double FrameRate { get; }
    /// <summary>El instante del último frame que devolvió GrabKeyframe o Grab (NaN si no se sabe).</summary>
    public double LastTime { get; private set; } = double.NaN;

    /// <param name="threads">Hilos del decodificador: pocos, va en segundo plano y no debe quitárselos a la reproducción.</param>
    public Thumbnailer(string path, int threads = 4)
    {
        Path = path;
        var format = (AVFormatContext*)null;
        FFmpegLib.Check(ffmpeg.avformat_open_input(&format, path, null, null), "avformat_open_input");
        _format = format;
        FFmpegLib.Check(ffmpeg.avformat_find_stream_info(_format, null), "avformat_find_stream_info");

        AVCodec* decoder = null;
        _stream = FFmpegLib.Check(ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &decoder, 0), "av_find_best_stream");
        for (var s = 0; s < _format->nb_streams; s++)
            if (s != _stream)
                _format->streams[s]->discard = AVDiscard.AVDISCARD_ALL;
        var stream = _format->streams[_stream];

        _codec = ffmpeg.avcodec_alloc_context3(decoder);
        FFmpegLib.Check(ffmpeg.avcodec_parameters_to_context(_codec, stream->codecpar), "avcodec_parameters_to_context");
        // Pocos hilos: va en segundo plano y no debe quitárselos a la reproducción ni al motor.
        _codec->thread_count = Math.Max(1, threads);
        FFmpegLib.Check(ffmpeg.avcodec_open2(_codec, decoder, null), "avcodec_open2");

        _frame = ffmpeg.av_frame_alloc();
        _kept = ffmpeg.av_frame_alloc();
        _ahead = ffmpeg.av_frame_alloc();
        _packet = ffmpeg.av_packet_alloc();
        _timeBase = stream->time_base;
        // Los mismos instantes que mpv y FrameDecoder: desde el inicio del archivo.
        _startOffset = _format->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : _format->start_time / (double)ffmpeg.AV_TIME_BASE;
        var rate = stream->avg_frame_rate.num > 0 ? stream->avg_frame_rate : stream->r_frame_rate;
        _frameDuration = rate.num > 0 && rate.den > 0 ? 1 / ffmpeg.av_q2d(rate) : 1 / 30.0;
        Duration = _format->duration > 0 ? _format->duration / (double)ffmpeg.AV_TIME_BASE
            : stream->duration > 0 ? stream->duration * ffmpeg.av_q2d(_timeBase) : 0;
        VideoWidth = stream->codecpar->width;
        VideoHeight = stream->codecpar->height;
        FrameRate = rate.num > 0 && rate.den > 0 ? ffmpeg.av_q2d(rate) : 0;
    }

    /// <summary>
    /// El keyframe que hay en o antes de "time" (el más cercano por detrás), escalado a "width" de ancho: se decodifica
    /// un solo frame, sin los que van detrás de él hasta el instante (para miniaturas de un vídeo entero, donde da igual
    /// unos segundos: en un vídeo con keyframes cada 10 s, uno en vez de cientos). Null si no se pudo.
    /// </summary>
    public (byte[] Pixels, int Width, int Height)? GrabKeyframe(double time, int width, CancellationToken token)
    {
        _lastTarget = double.NaN;
        ffmpeg.av_frame_unref(_ahead);
        _aheadValid = false;
        var ts = (long)Math.Floor((Math.Max(0, time) + _startOffset) / ffmpeg.av_q2d(_timeBase));
        if (ffmpeg.av_seek_frame(_format, _stream, ts, ffmpeg.AVSEEK_FLAG_BACKWARD) < 0)
            ffmpeg.av_seek_frame(_format, _stream, ts, 0);
        ffmpeg.avcodec_flush_buffers(_codec);
        _eof = false;
        try
        {
            // El primer paquete de keyframe del vídeo (tras buscar suele ser el primero que llega) y, enseguida, el final:
            // así el decodificador lo suelta sin esperar a más paquetes (con varios hilos se queda alguno dentro).
            for (var read = 0; read < 2000; read++)
            {
                token.ThrowIfCancellationRequested();
                if (ffmpeg.av_read_frame(_format, _packet) < 0)
                    return null;
                var key = _packet->stream_index == _stream && (_packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0;
                if (key)
                    ffmpeg.avcodec_send_packet(_codec, _packet);
                ffmpeg.av_packet_unref(_packet);
                if (key)
                    break;
            }
            ffmpeg.avcodec_send_packet(_codec, null);
            ffmpeg.av_frame_unref(_kept);
            if (ffmpeg.avcodec_receive_frame(_codec, _frame) != 0)
                return null;
            ffmpeg.av_frame_move_ref(_kept, _frame);
            LastTime = TimeOf(_kept, time);
            return Convert(_kept, width);
        }
        finally
        {
            // Tras vaciarlo, el decodificador no acepta más paquetes hasta reiniciarlo.
            ffmpeg.avcodec_flush_buffers(_codec);
            _eof = true;
        }
    }

    /// <summary>
    /// El frame que se ve en "time", escalado a "width" de ancho (el alto sigue la proporción de pantalla).
    /// Null si no se pudo decodificar. Con "sequential" (varios instantes en orden, como la tira de la barra de zoom),
    /// uno poco después del anterior se saca siguiendo la decodificación, sin volver a buscar.
    /// </summary>
    /// <param name="pastKeyframes">
    /// En modo seguido, seguir también más allá de ContinueWithin si buscar volvería a un keyframe que no pasa del
    /// instante anterior (vídeos con keyframes muy separados: buscar sería decodificar otra vez lo mismo).
    /// </param>
    /// <param name="budget">
    /// Si decodificar hasta el instante lleva más de esto, el último frame al que se llegó (antes del instante; su
    /// instante, en LastTime). En modo seguido, el siguiente sigue desde ahí.
    /// </param>
    public (byte[] Pixels, int Width, int Height)? Grab(double time, int width, CancellationToken token, bool sequential = false,
        bool pastKeyframes = false, TimeSpan? budget = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var stoppedEarly = false;
        // Desde el keyframe, el último frame que empieza en o antes del instante (con medio frame de margen).
        // Los frames salen en orden de presentación; el candidato se guarda aparte porque el siguiente
        // reutiliza _frame.
        var target = time + _frameDuration / 2;
        var resume = sequential && !_eof && !double.IsNaN(_lastTarget) && target - _lastTarget >= _frameDuration * 0.9
            && (target - _lastTarget <= ContinueWithin || pastKeyframes && KeyframeBefore(time) is { } key && key <= _lastTarget);
        _lastTarget = double.NaN;
        if (!resume)
        {
            var ts = (long)Math.Floor((Math.Max(0, time) + _startOffset) / ffmpeg.av_q2d(_timeBase));
            ffmpeg.av_seek_frame(_format, _stream, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);
            ffmpeg.avcodec_flush_buffers(_codec);
            ffmpeg.av_frame_unref(_ahead);
            _aheadValid = false;
            _eof = false;
        }

        var have = false;
        ffmpeg.av_frame_unref(_kept);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int result;
            if (_aheadValid)
            {
                // Siguiendo: el frame que ya se leyó tras el instante anterior es el primero.
                ffmpeg.av_frame_unref(_frame);
                ffmpeg.av_frame_move_ref(_frame, _ahead);
                _aheadValid = false;
                result = 0;
            }
            else
                result = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (result == 0)
            {
                var pts = _frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? _frame->best_effort_timestamp : _frame->pts;
                var frameTime = pts == ffmpeg.AV_NOPTS_VALUE ? time : pts * ffmpeg.av_q2d(_timeBase) - _startOffset;
                if (frameTime > target && have)
                {
                    if (sequential)
                    {
                        ffmpeg.av_frame_move_ref(_ahead, _frame);
                        _aheadValid = true;
                    }
                    break;
                }
                ffmpeg.av_frame_unref(_kept);
                ffmpeg.av_frame_move_ref(_kept, _frame);
                have = true;
                if (frameTime > target)
                    break; // ya el primero pasa del instante: se queda ese
                if (budget is { } limit && System.Diagnostics.Stopwatch.GetElapsedTime(started) > limit)
                {
                    stoppedEarly = true;
                    break;
                }
                continue;
            }
            if (result == ffmpeg.AVERROR_EOF || result != ffmpeg.AVERROR(ffmpeg.EAGAIN))
                break;

            if (ffmpeg.av_read_frame(_format, _packet) < 0)
            {
                _eof = true;
                ffmpeg.avcodec_send_packet(_codec, null); // vaciar lo que quede dentro del decodificador
                continue;
            }
            if (_packet->stream_index == _stream)
                ffmpeg.avcodec_send_packet(_codec, _packet);
            ffmpeg.av_packet_unref(_packet);
        }
        if (!have)
            return null;
        LastTime = TimeOf(_kept, time);
        if (sequential)
            _lastTarget = stoppedEarly ? LastTime + _frameDuration / 2 : target;
        return Convert(_kept, width);
    }

    private double TimeOf(AVFrame* frame, double fallback)
    {
        var pts = frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? frame->best_effort_timestamp : frame->pts;
        return pts == ffmpeg.AV_NOPTS_VALUE ? fallback : pts * ffmpeg.av_q2d(_timeBase) - _startOffset;
    }

    /// <summary>
    /// Instantes de los keyframes según el índice del contenedor, ordenados. En MKV, antes de buscar por primera vez solo
    /// está el primero (el índice se lee al buscar): se rehace cuando crece. Vacío si el archivo no tiene índice.
    /// </summary>
    public double[] KeyframeTimes()
    {
        var stream = _format->streams[_stream];
        var count = ffmpeg.avformat_index_get_entries_count(stream);
        if (_keyframes != null && count == _indexEntries)
            return _keyframes;
        _indexEntries = count;
        var times = new List<double>(count);
        for (var i = 0; i < count; i++)
        {
            var entry = ffmpeg.avformat_index_get_entry(stream, i);
            // En C es un campo de bits: "flags" son los 2 bits bajos.
            if ((entry->flags2_size30 & ffmpeg.AVINDEX_KEYFRAME) != 0 && entry->timestamp != ffmpeg.AV_NOPTS_VALUE)
                times.Add(entry->timestamp * ffmpeg.av_q2d(_timeBase) - _startOffset);
        }
        times.Sort();
        return _keyframes = [.. times];
    }

    /// <summary>
    /// Que el índice esté entero: en MKV solo se lee al buscar (un seek, sin decodificar nada). Si ya tiene más de una
    /// entrada, nada.
    /// </summary>
    public void LoadIndex()
    {
        if (KeyframeTimes().Length > 1 || Duration <= 0)
            return;
        var ts = (long)Math.Floor((Duration / 2 + _startOffset) / ffmpeg.av_q2d(_timeBase));
        ffmpeg.av_seek_frame(_format, _stream, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);
        ffmpeg.avcodec_flush_buffers(_codec);
        ffmpeg.av_frame_unref(_ahead);
        _aheadValid = false;
        _lastTarget = double.NaN;
        _eof = false;
    }

    /// <summary>El keyframe del índice en o antes de "time" (null si no hay índice).</summary>
    public double? KeyframeBefore(double time)
    {
        var times = KeyframeTimes();
        if (times.Length == 0)
            return null;
        var i = Array.BinarySearch(times, time + 0.001);
        i = i >= 0 ? i : ~i - 1;
        return i >= 0 ? times[i] : times[0];
    }

    private (byte[] Pixels, int Width, int Height) Convert(AVFrame* frame, int width)
    {
        var sar = frame->sample_aspect_ratio.num > 0 ? ffmpeg.av_q2d(frame->sample_aspect_ratio) : 1;
        var aspect = frame->width * sar / Math.Max(1, frame->height);
        var height = Math.Max(2, (int)Math.Round(width / aspect / 2) * 2);
        // A un búfer nativo con margen y luego al array, fila a fila (ver FFmpegLib.ScaleToBgra).
        var src = FFmpegLib.ScaleToBgra(ref _sws, frame, width, height, (int)SwsFlags.SWS_AREA, out var srcStride);
        try
        {
            var stride = width * 4;
            var pixels = new byte[stride * height];
            fixed (byte* dst = pixels)
                for (var y = 0; y < height; y++)
                    Buffer.MemoryCopy(src + (long)y * srcStride, dst + (long)y * stride, stride, stride);
            return (pixels, width, height);
        }
        finally
        {
            ffmpeg.av_free(src);
        }
    }

    public void Dispose()
    {
        var frame = _frame;
        ffmpeg.av_frame_free(&frame);
        var kept = _kept;
        ffmpeg.av_frame_free(&kept);
        var ahead = _ahead;
        ffmpeg.av_frame_free(&ahead);
        var packet = _packet;
        ffmpeg.av_packet_free(&packet);
        var codec = _codec;
        ffmpeg.avcodec_free_context(&codec);
        var format = _format;
        ffmpeg.avformat_close_input(&format);
        ffmpeg.sws_freeContext(_sws);
        _frame = null;
        _kept = null;
        _ahead = null;
        _packet = null;
        _codec = null;
        _format = null;
        _sws = null;
    }
}
