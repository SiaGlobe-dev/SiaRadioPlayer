/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Threading;
using Avalonia;

namespace SiaRadioPlayer;
internal static class Program
{
    private static Mutex? _single;
    [STAThread]
    public static void Main(string[] args)
    {
        _single = new Mutex(true, @"Local\SiaRadioPlayer_SingleInstance", out bool first);
        if (!first) return;
        try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); } catch (Exception ex) { Log("СБОЙ: " + ex); throw; }
    }
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
    public static void Log(string message)
    {
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "SiaRadioPlayer.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}", System.Text.Encoding.UTF8); } catch { }
    }
}
