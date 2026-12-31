/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SiaRadioPlayer;

/// Паспорт программы: имя, режим, версия и адрес магазина — в одном месте.
/// Имя exe и версия берутся из сборки, а не из config.json.
public static class AppInfo
{
    public const string Name = "SiaRadioPlayer";

    /// Тип сборки: решает компилятор, а не config.json.
    public static string Build =>
#if DEBUG
        "debug";
#else
        "release";
#endif

    /// Когда собран exe — по времени файла рядом с программой.
    public static string BuildTime
    {
        get
        {
            try
            {
                var exe = Path.Combine(AppContext.BaseDirectory, Name + ".exe");
                if (File.Exists(exe))
                    return File.GetLastWriteTime(exe).ToString("dd.MM.yyyy HH:mm");
            }
            catch { }

            return "—";
        }
    }

    /// Магазин обновлений: из config.json ("store"), иначе публичный сайт.
    public static string Store
    {
        get
        {
            try
            {
                var file = Path.Combine(AppContext.BaseDirectory, "config.json");
                if (File.Exists(file))
                {
                    var node = JsonNode.Parse(File.ReadAllText(file));
                    var store = node?["store"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(store)) return store!.TrimEnd('/');
                }
            }
            catch { }

            return "https://siaplc.ru";
        }
    }

    /// Версия из exe («0.1.1+Debug» → «0.1.1»).
    public static string Version
    {
        get
        {
            try
            {
                var exe = Path.Combine(AppContext.BaseDirectory, Name + ".exe");
                if (File.Exists(exe))
                {
                    var text = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "0.0.0";
                    var plus = text.IndexOf('+');
                    return plus > 0 ? text.Substring(0, plus) : text;
                }
            }
            catch { }

            return "0.0.0";
        }
    }
}
