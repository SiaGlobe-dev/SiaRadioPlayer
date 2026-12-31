/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.IO;

namespace SiaRadioPlayer.Services;

/// Журнал программы. Формат прежний: строки в template.log рядом с exe,
/// плюс память для формы «Журнал регистрации».
public interface ILogger
{
    void Info(string message);
    void Error(string message, Exception? error = null);
}

public sealed class FileLogger : ILogger
{
    public void Info(string message) => Write(message);

    public void Error(string message, Exception? error = null)
        => Write(error is null ? message : message + " — " + error.Message);

    private static void Write(string message)
    {
        Program.Log(message);
        Journal.Add(message);
    }
}
