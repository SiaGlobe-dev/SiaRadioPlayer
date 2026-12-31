/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SiaRadioPlayer.Models;

namespace SiaRadioPlayer.Services;

/// Откуда берутся станции: книга `Data\stations.json` рядом с exe.
public interface IStationRepository
{
    IReadOnlyList<Station> Load();
}

/// Книга станций в JSON. Станция опознаётся ГУИДом, адреса лежат списком `streams`
/// (основной + запасные). Старый текстовый формат `id;Имя;Жанр;Адрес` читается только
/// для миграции: из него собирается книга, значки переименовываются в `<гуид>.jpg`,
/// а старые файлы убираются в `Data\_old`.
public sealed class TextStationRepository : IStationRepository
{
    private const string JsonName = "stations.json";
    private const string Schema = "sia.radio.stations/2";

    private readonly ILogger _log;
    private readonly string _dir;
    private readonly bool _allowEmbedded;

    /// dir — папка данных; в программе это папка exe, в тестах — временная.
    public TextStationRepository(ILogger log, string? dir = null)
    {
        _log = log;
        _dir = dir ?? AppContext.BaseDirectory;
        _allowEmbedded = dir is null;
    }

    public IReadOnlyList<Station> Load()
    {
        var dataDir = Path.Combine(_dir, "Data");
        var jsonPath = Path.Combine(dataDir, JsonName);

        try
        {
            var jsonText = File.Exists(jsonPath)
                ? File.ReadAllText(jsonPath)
                : _allowEmbedded ? ReadEmbeddedText(JsonName) : null;

            if (!string.IsNullOrWhiteSpace(jsonText))
            {
                var fromJson = LoadJson(jsonText);
                if (fromJson.Count > 0)
                {
                    // Книга на диске может быть в старом виде (номера вместо ГУИДов, url/alternatives).
                    // Тогда один раз переписываем её в новый формат: ГУИДы, legacyId, streams, cover.
                    var oldFormat = !jsonText.Contains(Schema, StringComparison.Ordinal)
                                    || !jsonText.Contains("\"streams\"", StringComparison.Ordinal);

                    if (oldFormat || fromJson.Any(s => !IsGuid(s.Id)))
                    {
                        _log.Info("станции: книга в старом виде — перевожу на ГУИДы и потоки");
                        Upgrade(fromJson);
                        WriteJson(fromJson, jsonPath);
                        ParkOldTexts();
                    }

                    _log.Info("станции: книга stations.json — " + fromJson.Count
                              + ", с запасными адресами: " + fromJson.Count(s => s.Alternatives.Count > 0));
                    return fromJson;
                }

                _log.Info("станции: stations.json пуст — собираю из старых списков");
            }
        }
        catch (Exception e)
        {
            _log.Error("станции: stations.json — " + e.Message, e);
        }

        var migrated = MigrateFromText(dataDir);

        if (migrated.Count > 0)
        {
            WriteJson(migrated, jsonPath);
            MoveOldTexts(dataDir);
        }

        return migrated;
    }

    // ─────────────────────────── книга (JSON) ───────────────────────────

    /// `stations[].{ id (ГУИД), legacyId, name, genre, cover, streams[{url,kind,bitrate,primary}] }`.
    /// Читает и старый вид v1 (`url` + `alternatives`), чтобы книги не пришлось переделывать руками.
    private List<Station> LoadJson(string text)
    {
        var result = new List<Station>();

        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("stations", out var array) || array.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in array.EnumerateArray())
        {
            try
            {
                var station = ParseJsonStation(item);
                if (station is not null) result.Add(station);
            }
            catch (Exception e)
            {
                _log.Error("станции: запись книги — " + e.Message, e);
            }
        }

        return result;
    }

    private static Station? ParseJsonStation(JsonElement item)
    {
        var name = Text(item, "name");
        if (name.Length == 0) return null;

        var url = Text(item, "url");
        var alternatives = new List<string>();

        // Новый вид: streams — список адресов, первый (или primary) главный.
        if (item.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            var primary = "";

            foreach (var stream in streams.EnumerateArray())
            {
                var streamUrl = Text(stream, "url");
                if (streamUrl.Length == 0) continue;

                var isPrimary = stream.TryGetProperty("primary", out var flag) && flag.ValueKind == JsonValueKind.True;

                if (primary.Length == 0 || isPrimary)
                {
                    if (primary.Length > 0) alternatives.Add(primary);
                    primary = streamUrl;
                }
                else
                {
                    alternatives.Add(streamUrl);
                }
            }

            if (primary.Length > 0) url = primary;
        }

        // Старый вид: url + alternatives.
        if (item.TryGetProperty("alternatives", out var alt) && alt.ValueKind == JsonValueKind.Array)
        {
            foreach (var one in alt.EnumerateArray())
            {
                var value = one.ValueKind == JsonValueKind.String ? (one.GetString() ?? "").Trim() : "";
                if (value.Length > 0) alternatives.Add(value);
            }
        }

        if (url.Length == 0) return null;

        var isApi = IsApiUrl(url);

        // id бывает ГУИДом (новый вид) или числом (старый): число сохраняем как legacyId.
        var idText = Text(item, "id");
        var legacyFromId = 0;
        if (item.TryGetProperty("id", out var idNode) && idNode.ValueKind == JsonValueKind.Number)
            idNode.TryGetInt32(out legacyFromId);

        var legacyId = Number(item, "legacyId");
        if (legacyId == 0) legacyId = legacyFromId;

        var station = new Station
        {
            Id = IsGuidText(idText) ? idText : Migration.StableGuid(name),
            LegacyId = legacyId,
            Name = name,
            Genre = Text(item, "genre"),
            Url = url,
            Cover = Text(item, "cover"),
            OriginalUrl = isApi ? url : "",
            IsApiUrl = isApi,
            IsFavorite = item.TryGetProperty("favorite", out var fav) && fav.ValueKind == JsonValueKind.True
        };

        foreach (var altUrl in alternatives)
            if (!string.Equals(altUrl, url, StringComparison.OrdinalIgnoreCase) && !station.Alternatives.Contains(altUrl))
                station.Alternatives.Add(altUrl);

        return station;
    }

    /// Книга в новом формате: ГУИДы, legacyId и адреса объектами (вид потока и битрейт видны сразу).
    private void WriteJson(List<Station> stations, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var payload = new
            {
                schema = Schema,
                updated = DateTime.Now.ToString("yyyy-MM-dd"),
                note = "id — ГУИД станции; legacyId — прежний номер; streams — адреса: первый главный, остальные запасные",
                stations = stations.Select(s => new
                {
                    id = s.Id,
                    legacyId = s.LegacyId,
                    name = s.Name,
                    genre = s.Genre,
                    cover = s.Cover,
                    favorite = s.IsFavorite,
                    streams = s.AllUrls().Select((url, index) => new
                    {
                        url,
                        kind = Migration.Kind(url),
                        bitrate = Migration.Bitrate(url),
                        primary = index == 0
                    }).ToArray()
                }).ToArray()
            };

            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            File.WriteAllText(path, JsonSerializer.Serialize(payload, options), new UTF8Encoding(false));
            _log.Info("станции: книга записана — " + stations.Count + " (ГУИДы, Data\\" + JsonName + ")");
        }
        catch (Exception e)
        {
            _log.Error("станции: книгу не записать — " + e.Message, e);
        }
    }

    private static string Text(JsonElement item, string key)
        => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? "").Trim()
            : "";

    private static int Number(JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var value)) return 0;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => 0
        };
    }

    // ─────────────────────────── миграция со старого формата ───────────────────────────

    /// Собирает книгу из `music.txt` / `talk.txt`: ГУИД по имени, прежний номер в legacyId,
    /// значок `Stations\<номер>.jpg` переименовывается в `Stations\<гуид>.jpg`.
    private List<Station> MigrateFromText(string dataDir)
    {
        var result = new List<Station>();

        foreach (var name in new[] { "music.txt", "talk.txt" })
        {
            try
            {
                var file = Path.Combine(dataDir, name);
                var lines = File.Exists(file)
                    ? File.ReadAllLines(file)
                    : _allowEmbedded
                        ? ReadEmbeddedText(name)?.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                        : null;

                if (lines is null)
                {
                    _log.Info("станции: " + name + " не найден");
                    continue;
                }

                foreach (var line in lines)
                {
                    var station = ParseText(line);
                    if (station is null) continue;

                    station.Id = Migration.StableGuid(station.Name);
                    MoveIcon(station);
                    result.Add(station);
                }
            }
            catch (Exception e)
            {
                _log.Error("станции: " + name + " — " + e.Message, e);
            }
        }

        if (result.Count > 0) _log.Info("станции: миграция со старого формата — " + result.Count);

        return result;
    }

    /// Перевод книги со старого вида на ГУИДы: id = ГУИД по имени, прежний номер — в legacyId.
    /// Значки `Stations\<номер>.jpg` переименовываются в `Stations\<гуид>.jpg`.
    private void Upgrade(List<Station> stations)
    {
        foreach (var station in stations)
        {
            if (!IsGuid(station.Id))
            {
                if (int.TryParse(station.Id, out var legacy) && station.LegacyId == 0) station.LegacyId = legacy;
                station.Id = Migration.StableGuid(station.Name);
            }

            MoveIcon(station);
        }
    }

    private static bool IsGuid(string value) => IsGuidText(value);

    private static bool IsGuidText(string value)
        => value.Length == 36 && value.Count(c => c == '-') == 4;

    /// Значок станции: `Stations\18.jpg` → `Stations\<гуид>.jpg`. Путь кладём в cover.
    private void MoveIcon(Station station)
    {
        try
        {
            var folder = Path.Combine(_dir, "Stations");
            var target = Path.Combine(folder, station.Id + ".jpg");

            if (!File.Exists(target))
            {
                foreach (var extension in new[] { ".jpg", ".jpeg", ".png" })
                {
                    var source = Path.Combine(folder, station.LegacyId + extension);
                    if (!File.Exists(source)) continue;

                    File.Move(source, target);
                    _log.Info("миграция: значок " + station.LegacyId + extension + " → " + station.Id + ".jpg");
                    break;
                }
            }

            station.Cover = File.Exists(target) ? Path.Combine("Stations", station.Id + ".jpg") : "";
        }
        catch (Exception e)
        {
            _log.Error("миграция: значок станции " + station.Name + " — " + e.Message, e);
        }
    }

    /// Старые списки больше не нужны: в `Data\_old` (см. Migration.ParkOldFile).
    private void ParkOldTexts() => MoveOldTexts(Path.Combine(_dir, "Data"));

    private void MoveOldTexts(string dataDir)
    {
        foreach (var name in new[] { "music.txt", "talk.txt" })
            Migration.ParkOldFile(Path.Combine(dataDir, name), _log);
    }

    private static string? ReadEmbeddedText(string name)
    {
        try
        {
            using var raw = typeof(TextStationRepository).Assembly
                .GetManifestResourceStream("Data." + name);
            if (raw is null) return null;

            using var reader = new StreamReader(raw, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    /// Проверка «это API, а не поток» — ровно как в старой программе.
    private static bool IsApiUrl(string url)
        => url.Contains("101.ru/api", StringComparison.OrdinalIgnoreCase)
           || url.Contains("gpmradio.ru", StringComparison.OrdinalIgnoreCase)
           || url.Contains("getServers", StringComparison.OrdinalIgnoreCase)
           || url.Contains("hls", StringComparison.OrdinalIgnoreCase)
           || url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);

    /// `id;Имя;Жанр;Адрес` — четыре поля через точку с запятой (только для миграции).
    private static Station? ParseText(string line)
    {
        var text = line.Trim();
        if (text.Length == 0 || text.StartsWith('#')) return null;

        var parts = text.Split(';');
        if (parts.Length < 4) return null;
        if (!int.TryParse(parts[0].Trim(), out var id)) return null;

        var name = parts[1].Trim();
        var url = parts[3].Trim();
        if (name.Length == 0 || url.Length == 0) return null;

        var isApi = IsApiUrl(url);

        return new Station
        {
            LegacyId = id,
            Name = name,
            Genre = parts[2].Trim(),
            Url = url,
            OriginalUrl = isApi ? url : "",
            IsApiUrl = isApi
        };
    }
}
