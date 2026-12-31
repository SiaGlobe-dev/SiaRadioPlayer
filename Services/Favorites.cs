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

/// Избранные станции: список ГУИДов. Данные станции (имя, адреса) не дублируются —
/// они уже есть в книге станций по этому ГУИДу.
public interface IFavorites
{
    bool Contains(string id);
    IReadOnlyCollection<string> All { get; }

    /// Добавить или убрать станцию; меняет файл рядом с программой.
    bool Toggle(Station station);
}

public sealed class FileFavorites : IFavorites
{
    private const string FileName = "favorites.json";
    private const string LegacyName = "favorites.txt";
    private const string Schema = "sia.radio.favorites/2";

    private readonly ILogger _log;
    private readonly string _dir;
    private readonly bool _allowEmbedded;
    private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);

    public FileFavorites(ILogger log, string? dir = null)
    {
        _log = log;
        _dir = dir ?? AppContext.BaseDirectory;
        _allowEmbedded = dir is null;

        Load();
    }

    public IReadOnlyCollection<string> All => _ids.ToList();

    public bool Contains(string id) => !string.IsNullOrWhiteSpace(id) && _ids.Contains(id);

    public bool Toggle(Station station)
    {
        var added = _ids.Add(station.Id);
        if (!added) _ids.Remove(station.Id);

        Save();
        return added;
    }

    private string DataDir => Path.Combine(_dir, "Data");

    private void Load()
    {
        _ids.Clear();

        try
        {
            var file = Path.Combine(DataDir, FileName);

            if (File.Exists(file))
            {
                Read(File.ReadAllText(file));
            }
            else
            {
                MigrateFromText();
            }
        }
        catch (Exception e)
        {
            _log.Error("избранное: " + FileName + " — " + e.Message, e);
        }

        _log.Info("избранное: " + _ids.Count);
    }

    /// В файле может лежать:
    ///  - новый вид `{ "schema": …, "ids": ["гуид", …] }`;
    ///  - просто массив ГУИДов;
    ///  - прежний вид с полными записями станций — из них берём только ГУИДы.
    private void Read(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
        {
            AddIds(ids);
            return;
        }

        if (root.ValueKind == JsonValueKind.Array)
        {
            AddIds(root);
            return;
        }

        _log.Info("избранное: файл в неизвестном виде — начинаю список заново");
    }

    private void AddIds(JsonElement array)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = (item.GetString() ?? "").Trim();
                if (text.Length > 0) _ids.Add(text);
                continue;
            }

            if (item.ValueKind != JsonValueKind.Object) continue;

            // Прежний вид: { "Id": "гуид", "Name": … }. Нам нужен только гуид.
            var id = Text(item, "id");
            if (id.Length > 0) _ids.Add(id);
        }
    }

    private static string Text(JsonElement item, string key)
    {
        foreach (var property in item.EnumerateObject())
        {
            if (!string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase)) continue;

            return property.Value.ValueKind == JsonValueKind.String
                ? (property.Value.GetString() ?? "").Trim()
                : property.Value.ToString().Trim();
        }

        return "";
    }

    /// Старый `favorites.txt` (`номер;Имя;Жанр;Адрес`) → ГУИДы.
    private void MigrateFromText()
    {
        var lines = Lines();
        if (lines is null) return;

        var map = Migration.LegacyMap(DataDir);

        foreach (var line in lines)
        {
            var parts = line.Split(';');
            if (parts.Length < 2) continue;

            var name = parts[1].Trim();
            if (name.Length == 0) continue;

            if (int.TryParse(parts[0].Trim(), out var legacyId) && map.TryGetValue(legacyId, out var guid))
                _ids.Add(guid);
            else
                _ids.Add(Migration.StableGuid(name));
        }

        if (_ids.Count == 0) return;

        Save();
        _log.Info("избранное: миграция со старого формата — " + _ids.Count);
        Migration.ParkOldFile(Path.Combine(DataDir, LegacyName), _log);
    }

    private IEnumerable<string>? Lines()
    {
        var file = Path.Combine(DataDir, LegacyName);
        if (File.Exists(file)) return File.ReadAllLines(file);
        if (!_allowEmbedded) return null;

        try
        {
            using var raw = typeof(FileFavorites).Assembly.GetManifestResourceStream("Data." + LegacyName);
            if (raw is null) return null;

            using var reader = new StreamReader(raw, Encoding.UTF8);
            return reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }
        catch
        {
            return null;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);

            // Только ГУИДы: имя, жанр и адреса станции живут в книге станций.
            var payload = new
            {
                schema = Schema,
                updated = DateTime.Now.ToString("yyyy-MM-dd"),
                ids = _ids.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray()
            };

            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            File.WriteAllText(Path.Combine(DataDir, FileName),
                JsonSerializer.Serialize(payload, options), new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            _log.Error("избранное: не сохранилось — " + e.Message, e);
        }
    }
}
