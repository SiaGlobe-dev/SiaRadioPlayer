/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ManagedBass;
using SiaRadioPlayer.Models;

namespace SiaRadioPlayer.Services.Audio;

/// Звук радио — точный перенос старой программы (SiaRadioPlayerProf):
/// те же проверки, те же флаги HLS, тот же разбор адресов-API, та же буферизация
/// и та же поправка громкости. Отличие одно: создание потока всегда уходит в фон,
/// поэтому окно не замирает на «Радио Дача» и прочих медленных адресах.
public sealed class RadioAudioPlayer : IAudioPlayer
{
    private const int MinVolume = 0;
    private const int MaxVolume = 100;
    private const float MaxBassVolume = 0.86f;      // как в старой программе
    private const int BufferUpdateIntervalMs = 500;
    private const double DefaultBufferSeconds = 3.0;

    private readonly ILogger _log;
    private readonly IHttpClientFactory _http;
    private readonly HashSet<int> _streams = new();
    private readonly object _streamsGate = new();

    private int? _currentStreamHandle;
    private Station? _currentStation;
    private int _generation;
    private int _currentBitrate;
    private float _bufferLevel;
    private DateTime _playStartTime;
    private string? _lastError;
    private int _currentVolume = 50;
    private bool _bassInitialized;
    private bool _hlsPluginLoaded;
    private bool _isDisposed;

    public RadioAudioPlayer(ILogger log, IHttpClientFactory http)
    {
        _log = log;
        _http = http;

        try
        {
            _log.Info("звук: инициализация BASS");

            if (!LoadBassDlls())
            {
                _lastError = "Не удалось загрузить BASS: проверьте bass.dll и basshls.dll рядом с программой";
                _log.Error("звук: " + LastError);
                return;
            }

            if (!Bass.Init(-1, 44100, DeviceInitFlags.Default, IntPtr.Zero))
            {
                _lastError = "Ошибка инициализации звука: " + Describe(Bass.LastError);
                _log.Error("звук: " + LastError);
                return;
            }

            _bassInitialized = true;
            IsReady = true;

            // Сетевые таймауты BASS: иначе мёртвая станция держит поток минутами.
            Bass.Configure(Configuration.NetTimeOut, 5000);
            Bass.Configure(Configuration.NetReadTimeOut, 10000);

            _log.Info("звук: BASS готов, версия " + Bass.Version);

            try
            {
                var device = Bass.CurrentDevice;
                Bass.GetDeviceInfo(device, out var deviceInfo);
                _log.Info("звук: устройство " + device + " — " + deviceInfo.Name + " (включено: " + deviceInfo.IsEnabled + ")");
            }
            catch (Exception e)
            {
                _log.Error("звук: устройство не прочиталось — " + e.Message, e);
            }

            if (!LoadBassPlugins())
                _log.Info("звук: плагины не загружены, часть форматов может не играть");
        }
        catch (Exception e)
        {
            _lastError = e.Message;
            _log.Error("звук: " + e.Message, e);
        }
    }

    public bool IsReady { get; private set; }

    public bool IsPlaying
        => _currentStreamHandle is not (null or 0)
           && Bass.ChannelIsActive(_currentStreamHandle.Value) == PlaybackState.Playing;

    public float BufferLevel => _bufferLevel;
    public int CurrentBitrate => _currentBitrate;
    public string? CurrentStationName => _currentStation?.Name;
    public string? CurrentStationId => _currentStation?.Id;
    public string? LastError => _lastError;
    public int CurrentVolume => _currentVolume;

    public event EventHandler? Playing;
    public event EventHandler? Stopped;
    public event EventHandler? Paused;
    public event EventHandler<string>? Error;
    public event EventHandler<float>? BufferLevelUpdated;

    /// Включение станции. Прошлая гаснет СРАЗУ, нового потока не ждём.
    /// Открытие идёт без общей очереди: медленная станция не держит следующие клики,
    /// а устаревшие открытия сами себя освобождают по номеру попытки.
    public async Task<bool> PlayAsync(Station station, int initialVolume)
    {
        var gen = Interlocked.Increment(ref _generation);

        _log.Info("звук: ЗАПРОС включить «" + station.Name + "» (адрес " + station.Url + ")");
        _log.Info("звук: должно быть — играет только «" + station.Name + "», прошлая станция гаснет");

        // Прошлая станция и все известные потоки гасятся сразу.
        StopAllStreams();

        if (!_bassInitialized)
        {
            Fail("BASS не инициализирован. Проверьте bass.dll рядом с программой");
            return false;
        }

        _playStartTime = DateTime.Now;
        _lastError = null;

        var url = station.Url;
        if (station.IsApiUrl && station.OriginalUrl.Length > 0)
            url = await ResolveApiUrlAsync(station.OriginalUrl).ConfigureAwait(false);

        if (gen != Volatile.Read(ref _generation))
        {
            _log.Info("звук: «" + station.Name + "» отменена до открытия — выбрана другая станция");
            return false;
        }

        _log.Info("звук: открываю поток " + url);

        int streamHandle;
        var createTask = Task.Run(() => CreateStream(url, station.Name));

        try
        {
            // Как в старой программе: создание потока — в фоне, чтобы окно не висело.
            // И с общим пределом ожидания: станция, которая молчит, не держит программу.
            streamHandle = await createTask.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _log.Info("звук: «" + station.Name + "» не ответила за 10 секунд — бросаю");

            // Если поток всё же откроется позже — сразу освободить, чтобы не заиграл сам.
            _ = createTask.ContinueWith(task =>
            {
                if (task.Status == TaskStatus.RanToCompletion && task.Result != 0)
                {
                    _log.Info("звук: опоздавший поток «" + station.Name + "» освобождён");
                    FreeStream(task.Result);
                }
            }, TaskScheduler.Default);

            Fail("Станция не ответила за 10 секунд");
            return false;
        }
        catch (Exception e)
        {
            Fail("Ошибка создания потока: " + e.Message);
            return false;
        }

        if (streamHandle == 0)
        {
            Fail("Не удалось создать поток: " + Describe(Bass.LastError));
            return false;
        }

        Track(streamHandle, true);

        try
        {
            if (gen != Volatile.Read(ref _generation))
            {
                _log.Info("звук: «" + station.Name + "» открылась, но уже выбрана другая — освобождаю");
                FreeStream(streamHandle);
                return false;
            }

            // Перед включением убираем всё лишнее, кроме своего потока.
            StopAllStreams(keep: streamHandle);

            _currentStreamHandle = streamHandle;
            _currentStation = station;

            var info = Bass.ChannelGetInfo(streamHandle);
            _log.Info($"звук: формат {info.Frequency} Гц, каналов {info.Channels}");

            _currentBitrate = GetBitrate(streamHandle);

            _currentVolume = initialVolume;
            SetVolume(_currentVolume);

            if (!Bass.ChannelPlay(streamHandle))
            {
                var error = "Ошибка запуска воспроизведения: " + Describe(Bass.LastError);
                FreeStream(streamHandle);
                _currentStreamHandle = null;
                _currentStation = null;
                Fail(error);
                return false;
            }

            _log.Info("звук: ИГРАЕТ «" + station.Name + "» (поток " + streamHandle + ", состояние " + Bass.ChannelIsActive(streamHandle) + ")");

            _bufferLevel = 0;
            BufferLevelUpdated?.Invoke(this, 0);
            Playing?.Invoke(this, EventArgs.Empty);

            return true;
        }
        catch (Exception e)
        {
            FreeStream(streamHandle);
            _currentStreamHandle = null;
            _currentStation = null;
            Fail("Ошибка при настройке потока: " + e.Message);
            return false;
        }
    }
    /// Остановка: отменяет и текущий поток, и все открытые «в пути».
    public void Stop()
    {
        Interlocked.Increment(ref _generation);

        _log.Info("звук: ЗАПРОС стоп" + (_currentStation is null ? "" : " («" + _currentStation.Name + "»)"));
        _log.Info("звук: должно быть — тишина, ни одна станция не играет");

        StopAllStreams();

        _bufferLevel = 0;
        BufferLevelUpdated?.Invoke(this, 0);
        Stopped?.Invoke(this, EventArgs.Empty);

        _log.Info("звук: остановлено, играющих потоков нет");
    }

    /// Остановить и освободить все известные потоки.
    private void StopAllStreams(int keep = 0)
    {
        int[] handles;
        lock (_streamsGate)
        {
            handles = _streams.ToArray();
            _streams.Clear();
        }

        foreach (var handle in handles)
        {
            if (handle == keep) continue;
            StopOne(handle);
        }

        _currentStreamHandle = null;
        _currentStation = null;

        if (keep != 0) Track(keep, true);
    }

    private void StopOne(int handle)
    {
        try
        {
            _log.Info("звук: гашу поток " + handle);

            if (!Bass.ChannelStop(handle))
                _log.Info("звук: канал не остановился — " + Describe(Bass.LastError));

            if (!Bass.StreamFree(handle))
                _log.Info("звук: поток не освободился — " + Describe(Bass.LastError));
        }
        catch (Exception e)
        {
            _log.Error("звук: остановка потока " + handle + " — " + e.Message, e);
        }
    }

    private void FreeStream(int handle)
    {
        lock (_streamsGate) _streams.Remove(handle);
        StopOne(handle);
    }

    private void Track(int handle, bool add)
    {
        lock (_streamsGate)
        {
            if (add) _streams.Add(handle);
            else _streams.Remove(handle);
        }
    }
    public void Pause()
    {
        if (_currentStreamHandle is null or 0 || !IsPlaying) return;

        try
        {
            if (Bass.ChannelPause(_currentStreamHandle.Value))
            {
                Paused?.Invoke(this, EventArgs.Empty);
                _log.Info("радио: пауза");
            }
            else
            {
                _log.Info("радио: пауза не вышла — " + Describe(Bass.LastError));
            }
        }
        catch (Exception e)
        {
            _log.Error("радио: пауза — " + e.Message, e);
        }
    }

    public void Resume()
    {
        if (_currentStreamHandle is null or 0) return;

        try
        {
            if (Bass.ChannelIsActive(_currentStreamHandle.Value) == PlaybackState.Paused)
            {
                if (Bass.ChannelPlay(_currentStreamHandle.Value))
                {
                    Playing?.Invoke(this, EventArgs.Empty);
                    _log.Info("радио: продолжение");
                }
                else
                {
                    _log.Info("радио: продолжение не вышло — " + Describe(Bass.LastError));
                }
            }
        }
        catch (Exception e)
        {
            _log.Error("радио: продолжение — " + e.Message, e);
        }
    }

    public void SetVolume(int percent)
    {
        _currentVolume = Math.Clamp(percent, MinVolume, MaxVolume);

        if (_currentStreamHandle is null or 0) return;

        try
        {
            var value = _currentVolume / 100f * MaxBassVolume;

            if (!Bass.ChannelSetAttribute(_currentStreamHandle.Value, ChannelAttribute.Volume, value))
                _log.Info("радио: громкость не применилась — " + Describe(Bass.LastError));
        }
        catch (Exception e)
        {
            _log.Error("радио: громкость — " + e.Message, e);
        }
    }

    /// Короткое состояние для проверок: сколько потоков открыто и что с текущим.
    public string DebugState()
    {
        int open;
        lock (_streamsGate) open = _streams.Count;

        var handle = _currentStreamHandle;
        var active = handle is not (null or 0) ? Bass.ChannelIsActive(handle.Value) : PlaybackState.Stopped;

        var position = handle is not (null or 0) ? Bass.ChannelGetPosition(handle.Value) : 0;

        return "потоков=" + open + " текущий=" + (handle?.ToString() ?? "нет")
               + " состояние=" + active + " позиция=" + position;
    }

    public void Dispose()
    {
        if (_isDisposed) return;

        try
        {
            Stop();
            Bass.Free();
        }
        catch (Exception e)
        {
            _log.Error("радио: закрытие — " + e.Message, e);
        }

        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    /// Поток: HLS — с блоками (basshls), иначе обычный. Флаги как в старой программе.
    private int CreateStream(string url, string stationName)
    {
        _log.Info("звук: создаю поток для «" + stationName + "»: " + url);

        var isHls = url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
                    || url.Contains("hls", StringComparison.OrdinalIgnoreCase)
                    || url.Contains("playlist", StringComparison.OrdinalIgnoreCase);

        try
        {
            int handle;

            if (isHls && _hlsPluginLoaded)
            {
                _log.Info("радио: пробуем HLS");

                handle = Bass.CreateStream(url, 0, BassFlags.StreamDownloadBlocks | BassFlags.AutoFree, null);
                if (handle == 0)
                {
                    _log.Info("радио: HLS не вышел — " + Describe(Bass.LastError) + ", пробуем как обычный поток");
                    handle = Bass.CreateStream(url, 0, BassFlags.Default, null);
                }
            }
            else
            {
                if (isHls && !_hlsPluginLoaded)
                    _log.Info("радио: HLS-плагин не загружен, пробуем как обычный поток");

                handle = Bass.CreateStream(url, 0, BassFlags.Default, null);
            }

            if (handle == 0)
            {
                _log.Info("радио: поток не создан — " + Describe(Bass.LastError));
                return 0;
            }

            _log.Info("звук: поток открыт, handle " + handle);
            return handle;
        }
        catch (Exception e)
        {
            _log.Error("радио: исключение при создании потока — " + e.Message, e);
            return 0;
        }
    }

    /// Адрес-API вида 101.ru: вытащить из ответа поле urlStream.
    private async Task<string> ResolveApiUrlAsync(string apiUrl)
    {
        try
        {
            _log.Info("радио: разрешаем адрес-API " + apiUrl);

            var client = _http.CreateClient("radio");
            var response = await client.GetStringAsync(apiUrl).ConfigureAwait(false);

            const string marker = "\"urlStream\":\"";
            var start = response.IndexOf(marker, StringComparison.Ordinal);

            if (start >= 0)
            {
                start += marker.Length;
                var end = response.IndexOf('"', start);

                if (end > start)
                {
                    var streamUrl = response.Substring(start, end - start).Replace("\\/", "/");
                    _log.Info("радио: найден поток " + streamUrl);
                    return streamUrl;
                }
            }

            _log.Info("радио: в ответе API нет адреса потока");
            return apiUrl;
        }
        catch (Exception e)
        {
            _log.Error("радио: адрес-API не разрешился — " + e.Message, e);
            return apiUrl;
        }
    }

    private int GetBitrate(int handle)
    {
        try
        {
            if (Bass.ChannelGetAttribute(handle, ChannelAttribute.Bitrate, out float bitrate))
                return (int)bitrate;
        }
        catch { }

        try
        {
            var info = Bass.ChannelGetInfo(handle);
            if (info.Frequency > 0 && info.Channels > 0)
                return info.Frequency * info.Channels * 16 / 1000;
        }
        catch { }

        return 128;
    }

    /// Уровень звука 0..1 по данным потока: высокие 16 бит — левый канал, низкие — правый.
    /// Считается из данных, а не из выхода: видно, молчит декодер или молчит звуковая карта.
    public double ReadAudioLevel()
    {
        try
        {
            var handle = _currentStreamHandle;
            if (handle is null or 0) return 0;

            var packed = Bass.ChannelGetLevel(handle.Value);
            if (packed < 0) return 0;

            var left = packed & 0xFFFF;
            var right = (packed >> 16) & 0xFFFF;
            return Math.Max(left, right) / 65535.0;
        }
        catch
        {
            return 0;
        }
    }

    /// Буфер 0..1: доля скачанного от длины, для живого потока — по времени (как в старой).
    /// Читается по запросу — форма сама обновляет полоску раз в полсекунды.
    public float ReadBufferLevel()
    {
        try
        {
            var handle = _currentStreamHandle;
            if (handle is null or 0) return 0;

            float level;

            try
            {
                var downloaded = Bass.StreamGetFilePosition(handle.Value, FileStreamPosition.Download);
                var end = Bass.StreamGetFilePosition(handle.Value, FileStreamPosition.End);

                level = end > 0
                    ? Math.Min(1f, (float)downloaded / end)
                    : Math.Min(1f, (float)((DateTime.Now - _playStartTime).TotalSeconds / DefaultBufferSeconds));
            }
            catch
            {
                level = Math.Min(1f, (float)((DateTime.Now - _playStartTime).TotalSeconds / DefaultBufferSeconds));
            }

            // Живой поток без конца: через три секунды считаем буфер полным.
            var byTime = Math.Min(1f, (float)((DateTime.Now - _playStartTime).TotalSeconds / DefaultBufferSeconds));
            if (level < byTime) level = byTime;

            return Math.Max(level, Math.Min(1f, (float)((DateTime.Now - _playStartTime).TotalSeconds / DefaultBufferSeconds)));
        }
        catch
        {
            return 0;
        }
    }
    private bool LoadBassDlls()
    {
        try
        {
            var bassPath = Path.Combine(AppContext.BaseDirectory, "bass.dll");
            if (!File.Exists(bassPath))
            {
                _log.Error("звук: bass.dll не найден рядом с программой");
                return false;
            }

            if (LoadLibrary(bassPath) == IntPtr.Zero)
            {
                _log.Error("звук: bass.dll не загрузился, код " + Marshal.GetLastWin32Error());
                return false;
            }

            // Аддоны подгружаем заранее: BASS ищет их рядом с собой, а лежат они рядом с программой.
            foreach (var name in new[] { "bass_aac.dll", "basshls.dll" })
            {
                var addon = Path.Combine(AppContext.BaseDirectory, name);
                if (File.Exists(addon) && LoadLibrary(addon) != IntPtr.Zero)
                    _log.Info("звук: " + name + " загружен");
            }

            return true;
        }
        catch (Exception e)
        {
            _log.Error("звук: загрузка dll — " + e.Message, e);
            return false;
        }
    }

    /// Плагины-аддоны BASS: AAC (для .aacp и HLS с AAC) и HLS (для .m3u8).
    /// Без bass_aac.dll станции «Радио Монте-Карло», «Русское Радио» и подобные молчат.
    private bool LoadBassPlugins()
    {
        var loaded = false;

        foreach (var name in new[] { "bass_aac.dll", "basshls.dll" })
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, name);
                if (!File.Exists(path))
                {
                    _log.Info("звук: " + name + " рядом нет — этот вид потока не откроется");
                    continue;
                }

                var plugin = Bass.PluginLoad(path);
                if (plugin != 0)
                {
                    loaded = true;
                    if (name.Equals("basshls.dll", StringComparison.OrdinalIgnoreCase)) _hlsPluginLoaded = true;

                    _log.Info("звук: плагин загружен — " + name);
                    continue;
                }

                _log.Info("звук: плагин не загрузился — " + name + ": " + Describe(Bass.LastError));

                if (LoadLibrary(path) != IntPtr.Zero)
                {
                    loaded = true;
                    if (name.Equals("basshls.dll", StringComparison.OrdinalIgnoreCase)) _hlsPluginLoaded = true;

                    _log.Info("звук: " + name + " загружен через LoadLibrary");
                }
            }
            catch (Exception e)
            {
                _log.Error("звук: плагин " + name + " — " + e.Message, e);
            }
        }

        return loaded;
    }

    private void Fail(string message)
    {
        _lastError = message;
        _log.Error("радио: " + message);
        Error?.Invoke(this, message);
    }

    /// Код ошибки BASS — человеческим языком, как в старой программе.
    private static string Describe(Errors error) => error switch
    {
        Errors.OK => "Нет ошибки",
        Errors.Memory => "Недостаточно памяти",
        Errors.FileOpen => "Не удалось открыть URL (проверьте интернет-соединение)",
        Errors.Driver => "Ошибка драйвера звуковой карты",
        Errors.BufferLost => "Буфер потерян",
        Errors.Handle => "Неверный handle",
        Errors.Position => "Неверная позиция",
        Errors.Init => "BASS не инициализирован (проверьте наличие bass.dll)",
        Errors.Start => "Ошибка запуска потока",
        Errors.SSL => "SSL ошибка (проблема с сертификатом)",
        Errors.NoChannel => "Нет свободных каналов",
        Errors.Type => "Неподдерживаемый тип аудио",
        Errors.Unknown => "Неизвестная ошибка",
        _ => "Код ошибки: " + (int)error
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string lpFileName);
}
