/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SiaRadioPlayer.Models;

/// Одна радиостанция: имя, жанр, адреса потоков и обложка.
/// Опознаётся ГУИДом (id), а не порядковым номером: номер остался только как legacyId
/// для старых файлов избранного и громкости — по нему делается миграция.
public sealed class Station : INotifyPropertyChanged
{
    private string _id = "";
    private bool _favorite;
    private string _name = "";
    private string _genre = "";
    private string _url = "";
    private string _cover = "";
    private string _originalUrl = "";
    private bool _isApiUrl;

    /// ГУИД станции: им связаны книга станций, избранное, громкость и файл обложки.
    public string Id { get => _id; set => Set(ref _id, value); }

    /// Прежний номер из старой книги (18, 32…): только для миграции старых файлов.
    public int LegacyId
    {
        get => _legacyId;
        set => Set(ref _legacyId, value);
    }

    private int _legacyId;

    /// Станция в избранном — для звёздочки в списке.
    public bool IsFavorite
    {
        get => _favorite;
        set
        {
            if (!Set(ref _favorite, value)) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteMark)));
        }
    }

    /// Звёздочка в списке: пусто — не в избранном.
    public string FavoriteMark => _favorite ? "★" : "";

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Genre { get => _genre; set => Set(ref _genre, value); }

    /// Основной адрес потока.
    public string Url { get => _url; set => Set(ref _url, value); }

    /// Обложка: путь относительно папки программы, например `Stations\<гуид>.jpg`.
    public string Cover { get => _cover; set => Set(ref _cover, value); }

    /// Адрес, который надо «разрешить» перед включением (API 101.ru и подобные).
    public string OriginalUrl { get => _originalUrl; set => Set(ref _originalUrl, value); }

    /// Запасные адреса этой же станции: если основной не заиграл, пробуем по порядку.
    /// Это адреса того же эфира на другом хосте или в другом формате (MP3 вместо AAC+).
    public List<string> Alternatives { get; } = new();

    /// Станция отдаёт не поток, а API-ответ со ссылкой на поток.
    public bool IsApiUrl { get => _isApiUrl; set => Set(ref _isApiUrl, value); }

    /// Все адреса по порядку: основной, потом запасные. Пустые пропускаются.
    public List<string> AllUrls()
    {
        var list = new List<string>(Alternatives.Count + 1);
        if (!string.IsNullOrWhiteSpace(Url)) list.Add(Url.Trim());

        foreach (var url in Alternatives)
            if (!string.IsNullOrWhiteSpace(url) && !list.Contains(url.Trim()))
                list.Add(url.Trim());

        return list;
    }

    public string Subtitle => Genre.Length > 0 ? Genre : Url;

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
