/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SiaRadioPlayer.Services;

/// Переход со старого формата на новый: номера станций → ГУИДы, значки `18.jpg` → `<гуид>.jpg`,
/// списки `*.txt` → `*.json`. Всё делается один раз: если файлы нового формата уже есть,
/// миграция ничего не трогает.
public static class Migration
{
    /// ГУИД станции по её имени: одинаковый при каждом запуске, пока имя не меняли.
    /// Так миграция не «плодит» новые идентификаторы при повторном чтении старого списка.
    public static string StableGuid(string seed)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(seed ?? ""));
        var text = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{text.Substring(0, 8)}-{text.Substring(8, 4)}-{text.Substring(12, 4)}-{text.Substring(16, 4)}-{text.Substring(20, 12)}";
    }

    /// Вид потока по адресу — то, что раньше писали словами в скобках.
    public static string Kind(string url)
    {
        var text = (url ?? "").ToLowerInvariant();

        if (text.Contains(".m3u8")) return "hls";
        if (text.Contains(".aacp")) return "aacp";
        if (text.Contains(".aac")) return "aac";
        if (text.Contains(".mp3")) return "mp3";
        if (text.Contains(".ogg")) return "ogg";

        return "stream";
    }

    /// Битрейт из имени файла: `rusradio96.aacp` → 96.
    /// Хвост берём только осмысленный: у `studio2132.aacp` четыре цифры — это имя станции плюс 32,
    /// а не 132. Поэтому проверяем три последние цифры, затем две — и только из стандартных.
    public static int Bitrate(string url)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            url ?? "", @"(\d+)\.(?:aacp|aac|mp3|ogg|m3u8)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        if (!match.Success) return 0;

        var digits = match.Groups[1].Value;

        foreach (var take in new[] { 3, 2 })
        {
            if (digits.Length < take) continue;
            if (int.TryParse(digits.Substring(digits.Length - take), out var value) && IsStandardBitrate(value)) return value;
        }

        return 0;
    }

    /// Битрейты, которые реально встречаются у радио: остальное — часть имени станции.
    private static readonly int[] StandardBitrates = { 24, 32, 48, 56, 64, 96, 112, 128, 160, 192, 224, 256, 320 };

    public static bool IsStandardBitrate(int value) => Array.IndexOf(StandardBitrates, value) >= 0;

    /// Карта «старый номер → ГУИД» из готовой книги станций.
    /// Нужна избранному и громкости, чтобы перевести свои старые файлы.
    public static Dictionary<int, string> LegacyMap(string dataDir)
    {
        var map = new Dictionary<int, string>();

        try
        {
            var path = Path.Combine(dataDir, "stations.json");
            if (!File.Exists(path)) return map;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("stations", out var stations)) return map;

            foreach (var item in stations.EnumerateArray())
            {
                if (!item.TryGetProperty("legacyId", out var legacy) || !legacy.TryGetInt32(out var number)) continue;
                if (!item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) continue;

                var guid = (id.GetString() ?? "").Trim();
                if (guid.Length > 0) map[number] = guid;
            }
        }
        catch
        {
            // книга ещё не написана — карта нужна только для миграции, без неё просто нет соответствий
        }

        return map;
    }

    /// Старый текстовый файл больше не нужен: убираем в `Data\_old`, а не удаляем —
    /// чтобы человек мог вернуться и посмотреть, что было.
    public static void ParkOldFile(string file, ILogger log)
    {
        try
        {
            if (!File.Exists(file)) return;

            var dir = Path.Combine(Path.GetDirectoryName(file)!, "_old");
            Directory.CreateDirectory(dir);

            var target = Path.Combine(dir, Path.GetFileName(file));
            if (File.Exists(target)) File.Delete(target);

            File.Move(file, target);
            log.Info("миграция: старый файл убран в Data\\_old\\" + Path.GetFileName(file));
        }
        catch (Exception e)
        {
            log.Error("миграция: старый файл не убрать — " + e.Message, e);
        }
    }
}
