/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using NAudio.CoreAudioApi;

namespace SiaRadioPlayer.Services.Audio;

/// Системная громкость Windows — второй регулятор в окне, как в старой программе.
public interface ISystemVolume
{
    int Get();
    void Set(int percent);

    /// Имя устройства вывода, чью громкость регулируем (для журнала и проверок).
    string DeviceName { get; }
}

public sealed class WindowsSystemVolume : ISystemVolume
{
    private readonly ILogger _log;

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

    public int Get()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
        }
        catch (Exception e)
        {
            _log.Error("системная громкость: " + e.Message, e);
            return 50;
        }
    }

    public void Set(int percent)
    {
        try
        {
            var value = Math.Clamp(percent, 0, 100) / 100f;

            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            device.AudioEndpointVolume.MasterVolumeLevelScalar = value;

            _log.Info("системная громкость: " + Math.Round(value * 100) + "% на «" + device.FriendlyName + "»");
        }
        catch (Exception e)
        {
            _log.Error("системная громкость: " + e.Message, e);
        }
    }
}
