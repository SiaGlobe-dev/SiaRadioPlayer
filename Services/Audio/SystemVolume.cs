/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using NAudio.CoreAudioApi;

namespace SiaRadioPlayer.Services.Audio;

/// Громкость выбранного устройства вывода или системного по умолчанию.
public interface ISystemVolume
{
    /// Имя устройства Windows по умолчанию.
    string DeviceName { get; }

    /// Имя устройства, которым реально управляет правый регулятор.
    string TargetDeviceName { get; }

    /// null — управлять устройством по умолчанию; иначе — endpoint с этим FriendlyName.
    void SelectTarget(string? friendlyName);

    int Get();
    int GetDefault();
    void Set(int percent);
}

public sealed class WindowsSystemVolume : ISystemVolume
{
    private readonly ILogger _log;
    private string? _targetName;

    public WindowsSystemVolume(ILogger log) => _log = log;

    public string DeviceName
    {
        get
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return device.FriendlyName;
            }
            catch (Exception e)
            {
                _log.Error("системная громкость: устройство — " + e.Message, e);
                return "";
            }
        }
    }

    public string TargetDeviceName => string.IsNullOrWhiteSpace(_targetName) ? DeviceName : _targetName!;

    public void SelectTarget(string? friendlyName)
        => _targetName = string.IsNullOrWhiteSpace(friendlyName) ? null : friendlyName.Trim();

    public int Get() => Read(_targetName);

    public int GetDefault() => Read(null);

    private int Read(string? friendlyName)
    {
        try
        {
            using var device = Open(friendlyName);
            return (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
        }
        catch (Exception e)
        {
            _log.Error("громкость устройства" + (friendlyName is null ? " по умолчанию" : " «" + friendlyName + "»") + ": чтение — " + e.Message, e);
            return -1;
        }
    }

    public void Set(int percent)
    {
        try
        {
            var value = Math.Clamp(percent, 0, 100) / 100f;
            using var device = Open(_targetName);
            device.AudioEndpointVolume.MasterVolumeLevelScalar = value;
            _log.Info("громкость устройства «" + device.FriendlyName + "»: " + Math.Clamp(percent, 0, 100) + "%");
        }
        catch (Exception e)
        {
            _log.Error("громкость устройства «" + TargetDeviceName + "»: запись — " + e.Message, e);
        }
    }

    /// MMDevice для адресного управления. При ошибке имени не подменяем чужое устройство молча:
    /// исключение уходит в журнал и в контроллер, чтобы ползунок не изменил CABLE вместо цели.
    private MMDevice Open(string? friendlyName)
    {
        var enumerator = new MMDeviceEnumerator();
        try
        {
            if (!string.IsNullOrWhiteSpace(friendlyName))
            {
                foreach (var candidate in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    if (string.Equals(candidate.FriendlyName, friendlyName, StringComparison.OrdinalIgnoreCase))
                    {
                        enumerator.Dispose();
                        return candidate;
                    }
                    candidate.Dispose();
                }
                throw new InvalidOperationException("активное устройство вывода «" + friendlyName + "» не найдено");
            }
            try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
            finally { enumerator.Dispose(); }
        }
        catch
        {
            enumerator.Dispose();
            throw;
        }
    }
}
