/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Threading.Tasks;
using SiaRadioPlayer.Models;

namespace SiaRadioPlayer.Services.Audio;

/// Радио: включить станцию, пауза, продолжение, стоп, громкость.
/// Интерфейс повторяет старую программу — View и ViewModel про BASS не знают.
public interface IAudioPlayer : IDisposable
{
    /// BASS поднялся (bass.dll нашлась и загрузилась).
    bool IsReady { get; }

    bool IsPlaying { get; }

    /// Буфер 0..1 (как в старой программе), читается по запросу.
    float ReadBufferLevel();

    /// Уровень звука сейчас, 0..1 — для индикатора рядом с громкостью.
    /// Считается из данных потока: ноль означает, что звук не идёт (декодер или выход).
    double ReadAudioLevel();

    int CurrentBitrate { get; }
    string? CurrentStationName { get; }
    string? CurrentStationId { get; }
    string? LastError { get; }
    int CurrentVolume { get; }

    /// Включить станцию; прошлая сразу гаснет. Создание потока — в фоне, чтобы окно не висело.
    Task<bool> PlayAsync(Station station, int initialVolume);

    void Stop();
    void Pause();
    void Resume();

    /// Громкость 0..100 (внутри — поправка как в старой программе).
    void SetVolume(int percent);

    /// Короткое состояние звука для проверок (потоки, текущий, состояние).
    string DebugState();

    event EventHandler? Playing;
    event EventHandler? Stopped;
    event EventHandler? Paused;
    event EventHandler<string>? Error;
    event EventHandler<float>? BufferLevelUpdated;
}
