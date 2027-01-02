/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using Avalonia;

namespace SiaRadioPlayer;
internal static class Program
{
    private const int DefaultApiPort = 48960;
    private const int WakeAttempts = 20;
    private static Mutex? _single;

    [STAThread]
    public static void Main(string[] args)
    {
        _single = new Mutex(true, @"Local\SiaRadioPlayer_SingleInstance", out bool first);
        Log($"запуск: pid={Environment.ProcessId}, первая копия={first}, аргументов={args.Length}");
        if (!first)
        {
            WakeFirstInstance();
            return;
        }
        try
        {
            Log("главная копия: запуск Avalonia");
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            Log("главная копия: цикл приложения завершён");
        }
        catch (Exception ex) { Log("СБОЙ: " + ex); throw; }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    /// Порт из config.json; без файла или с некорректным значением — штатный 48960.
    private static int ApiPort()
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "config.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.TryGetProperty("port", out var p) && p.TryGetInt32(out var port) && port > 0 && port < 65536)
                return port;
        }
        catch { }
        return DefaultApiPort;
    }

    /// Вторая копия не запускает второе радио: будит окно уже работающей
    /// первой копии через её локальный API. Маршрут /api/window — только
    /// локальный показ окна, без токена: на чистой установке api.token нет.
    /// Первая может ещё поднимать API, поэтому до 20 попыток с паузой 250 мс.
    private static void WakeFirstInstance()
    {
        int port = ApiPort();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        string? last = null;
        for (int attempt = 1; attempt <= WakeAttempts; attempt++)
        {
            try
            {
                string url = $"http://127.0.0.1:{port}/api/window";
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using var response = http.SendAsync(request).GetAwaiter().GetResult();
                string reply = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                bool ok = false, visible = false;
                try
                {
                    using var doc = JsonDocument.Parse(reply);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        ok = doc.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                        visible = doc.RootElement.TryGetProperty("visible", out var v) && v.ValueKind == JsonValueKind.True;
                    }
                }
                catch { }
                Log($"вторая копия: показ окна, попытка {attempt}/{WakeAttempts} → HTTP {(int)response.StatusCode}, ok={ok}, visible={visible}");
                if (response.IsSuccessStatusCode && ok && visible)
                {
                    Log("вторая копия: первая копия подтвердила показ окна из трея");
                    return;
                }
                last = $"HTTP {(int)response.StatusCode}: {reply[..Math.Min(reply.Length, 180)]}";
            }
            catch (Exception ex)
            {
                last = ex.GetType().Name + ": " + ex.Message;
                Log($"вторая копия: показ окна, попытка {attempt}/{WakeAttempts} не удалась — {last}");
            }
            if (attempt < WakeAttempts) Thread.Sleep(250);
        }
        Log("вторая копия: НЕ удалось показать окно первой копии — " + last);
    }

    public static void Log(string message)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "SiaRadioPlayer.log");
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try { File.AppendAllText(path, line, Encoding.UTF8); return; }
            catch (IOException) when (attempt < 3) { Thread.Sleep(25); }
            catch { return; }
        }
    }
}
