/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace SiaRadioPlayer.Services;

/// Громкость каждой станции: ГУИД → число 0…100. Имя и адрес не дублируются —
/// они живут в книге станций, ГУИД уже указывает, о какой станции речь.
public interface IVolumeStore
{
    int? Get(string stationId);
    void Set(string stationId, string name, int percent);
}

public sealed class FileVolumeStore : IVolumeStore
{
    private const string FileName = "volumes.json";
    private const string LegacyName = "station_volumes.txt";
    private const string Schema = "sia.radio.volumes/2";

    private readonly ILogger _log;
    private readonly string _dir;
    private readonly Dictionary<string, int> _items = new(StringComparer.OrdinalIgnoreCase);

    public FileVolumeStore(ILogger log, string? dir = null)
    {
        _log = log;
        _dir = dir ?? AppContext.BaseDirectory;

        Load();
    }

    private string DataDir => Path.Combine(_dir, "Data");

    public int? Get(string stationId)
        => !string.IsNullOrWhiteSpace(stationId) && _items.TryGetValue(stationId, out var value) ? value : null;

    /// name оставлен для совместимости вызовов: в файле теперь только число.
    public void Set(string stationId, string name, int percent)
    {
        if (string.IsNullOrWhiteSpace(stationId)) return;

        _items[stationId] = Math.Clamp(percent, 0, 100);
        Save();
    }

    private void Load()
    {
        var file = Path.Combine(DataDir, FileName);

        try
        {
            if (File.Exists(file))
            {
                Read(File.ReadAllText(file));
                return;
            }

            MigrateFromText();
        }
        catch (Exception e)
        {
            _log.Error("громкость станций: " + FileName + " — " + e.Message, e);
        }
    }

    /// Новый вид `{ "volumes": { "гуид": 55 } }`; прежний — `{ "гуид": { "Name": …, "Volume": 55 } }`.
    private void Read(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object) return;

        if (root.TryGetProperty("volumes", out var volumes) && volumes.ValueKind == JsonValueKind.Object)
        {
            AddMap(volumes);
            return;
        }

        AddMap(root);
    }

    private void AddMap(JsonElement map)
    {
        foreach (var property in map.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var number))
            {
                _items[property.Name] = Math.Clamp(number, 0, 100);
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.Object) continue;

            foreach (var inner in property.Value.EnumerateObject())
            {
                if (!string.Equals(inner.Name, "volume", StringComparison.OrdinalIgnoreCase)) continue;
                if (inner.Value.TryGetInt32(out var old)) _items[property.Name] = Math.Clamp(old, 0, 100);
            }
        }
    }

    /// Старый `station_volumes.txt` (`номер;Имя;громкость`) → ГУИД → число.
    private void MigrateFromText()
    {
        var file = Path.Combine(DataDir, LegacyName);
        if (!File.Exists(file)) return;

        var map = Migration.LegacyMap(DataDir);

        foreach (var line in File.ReadAllLines(file))
        {
            var parts = line.Split(';');
            if (parts.Length < 3) continue;
            if (!int.TryParse(parts[0].Trim(), out var legacyId)) continue;
            if (!int.TryParse(parts[2].Trim(), out var volume)) continue;

            var id = map.TryGetValue(legacyId, out var guid) ? guid : Migration.StableGuid(parts[1].Trim());
            _items[id] = Math.Clamp(volume, 0, 100);
        }

        if (_items.Count == 0) return;

        Save();
        _log.Info("громкость станций: миграция со старого формата — " + _items.Count);
        Migration.ParkOldFile(file, _log);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);

            var payload = new
            {
                schema = Schema,
                updated = DateTime.Now.ToString("yyyy-MM-dd"),
                volumes = _items
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(pair => pair.Key, pair => pair.Value)
            };

            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            File.WriteAllText(Path.Combine(DataDir, FileName),
                JsonSerializer.Serialize(payload, options), new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            _log.Error("громкость станций: не сохранилась — " + e.Message, e);
        }
    }
}
