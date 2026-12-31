/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;

namespace SiaRadioPlayer.Services;

/// Журнал регистрации в памяти: его читает отдельная форма на весь экран.
/// Пишется всё, что попадает в журнал программы (старт, радио, ошибки).
public static class Journal
{
    private const int MaxLines = 2000;
    private static readonly List<string> LinesList = new();
    private static readonly object Gate = new();

    /// Строка добавилась — форма журнала подхватывает на лету.
    public static event Action<string>? Added;

    public static IReadOnlyList<string> Lines
    {
        get
        {
            lock (Gate) return LinesList.ToArray();
        }
    }

    public static void Add(string message)
    {
        var line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + message;

        lock (Gate)
        {
            LinesList.Add(line);

            if (LinesList.Count > MaxLines)
                LinesList.RemoveRange(0, LinesList.Count - MaxLines);
        }

        try { Added?.Invoke(line); } catch { }
    }

    /// Очистить только память журнала (файл остаётся).
    public static void Clear()
    {
        lock (Gate) LinesList.Clear();
        Add("журнал: очищен");
    }
}
