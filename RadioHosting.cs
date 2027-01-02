/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Composition;
using SiaGlobe.UI.Kit.Contracts;

namespace SiaRadioPlayer;

public partial class App : Application
{
    internal static bool IsShuttingDown;
    private TrayIcon? _tray;
    private MainWindow? _win;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    internal static WindowIcon? Icon()
    {
        try
        {
            using var raw = typeof(App).Assembly.GetManifestResourceStream("SiaRadioPlayer.icon.ico");
            if (raw is null) return null;
            var ms = new MemoryStream();
            raw.CopyTo(ms);
            ms.Position = 0;
            return new WindowIcon(ms);
        }
        catch { return null; }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string dir = AppContext.BaseDirectory;
            var host = new RadioHost(Path.Combine(dir, "lang"));
            var asm = typeof(App).Assembly;
            string mr = asm.GetManifestResourceNames().Single(n => n.EndsWith("ui.manifest.json", StringComparison.Ordinal));
            string json;
            using (var s = asm.GetManifestResourceStream(mr)!)
            using (var r = new StreamReader(s, Encoding.UTF8))
                json = r.ReadToEnd();
            var rt = SiaUiBootstrap.Use(SiaManifestLoader.Load(json), host, Path.Combine(dir, "ui.json"), Path.Combine(dir, "config.json"));
            rt.ApplyToApplication();
            var icon = Icon();
            _win = new MainWindow(rt, host);
            if (icon is not null) _win.Icon = icon;
            var menu = new NativeMenu();
            var open = new NativeMenuItem(host["tray.open"]);
            open.Click += (_, _) => ShowWindow();
            menu.Add(open);
            menu.Add(new NativeMenuItemSeparator());
            var exit = new NativeMenuItem(host["tray.exit"]);
            exit.Click += (_, _) => { IsShuttingDown = true; desktop.Shutdown(); };
            menu.Add(exit);
            _tray = new TrayIcon { Icon = icon, ToolTipText = host["tray.tooltip"], Menu = menu, IsVisible = true };
            _tray.Clicked += (_, _) => ShowWindow();
            var icons = new TrayIcons();
            TrayIcon.SetIcons(this, icons);
            icons.Add(_tray);
            if (rt.State.StartInTray)
            {
                // Галочка «Запускать свёрнуто в трей»: окно не показываем, но радио живёт в фоне.
                _win.ShowInTaskbar = false;
                _win.PrepareStartup();
            }
            else
            {
                desktop.MainWindow = _win;
                _win.Show();
            }
            desktop.Exit += (_, _) => { _win?.StopWork(); _tray?.Dispose(); };
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal void ShowWindow()
    {
        if (_win is null) return;
        bool wasVisible = _win.IsVisible;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = _win;
        // Это только разворачивание уже живого окна. Звук и состояние не пересоздаются.
        if (!_win.IsVisible) _win.Show();
        _win.ShowInTaskbar = true;
        _win.WindowState = WindowState.Maximized;
        _win.Activate();
        Program.Log($"показ окна из трея: pid={Environment.ProcessId}, было видно={wasVisible}, visible={_win.IsVisible}, state={_win.WindowState}");
    }
}

public sealed class RadioHost : ISiaProgramHost
{
    private readonly Dictionary<string, Dictionary<string, string>> _t = new(StringComparer.OrdinalIgnoreCase);
    private string _l = "ru";

    public RadioHost(string dir)
    {
        foreach (var c in new[] { "ru", "en", "zh" })
        {
            string p = Path.Combine(dir, c + ".json");
            if (!File.Exists(p)) continue;
            try
            {
                using var d = JsonDocument.Parse(File.ReadAllText(p));
                var t = new Dictionary<string, string>();
                foreach (var x in d.RootElement.GetProperty("strings").EnumerateObject())
                    t[x.Name] = x.Value.GetString() ?? x.Name;
                _t[c] = t;
            }
            catch { }
        }
    }

    public string this[string k]
    {
        get
        {
            if (_t.TryGetValue(_l, out var t) && t.TryGetValue(k, out var v)) return v;
            if (_t.TryGetValue("ru", out var r) && r.TryGetValue(k, out var f)) return f;
            return k;
        }
    }

    public string ApplicationId => "SiaRadioPlayer";
    public string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.70";

    public string BuildMode
    {
        get
        {
#if DEBUG
            return "debug";
#else
            return "release";
#endif
        }
    }

    public string BuildTime => "—";
    public string BookNumber => "SiaRadioPlayer";
    public string GetText(string k) => this[k];

    public string FormatText(string k, params object[] a)
    {
        try { return string.Format(CultureInfo.InvariantCulture, this[k], a); }
        catch { return this[k]; }
    }

    public void SetLanguage(string l)
    {
        l = (l ?? "").ToLowerInvariant();
        if (_t.ContainsKey(l)) _l = l;
    }

    public string PipeName => "sia.radioplayer";
    public int CommandCount => 0;
    public event Action<int>? CommandCountChanged { add { } remove { } }

    public string? ExecuteCommand(string cmd)
    {
        if (cmd != SiaBuiltInCommands.UpdatesCheck) return null;
        var launch = RadioUpdate.TryOpen();
        if (launch.Started) return this["settings.update_started"];
        SiaGlobe.UI.Kit.Windows.SiaUpdateNoticeWindow.ShowForActive(launch);
        return SiaGlobe.UI.Kit.Windows.SiaUpdateNoticeWindow.MessageForActive(launch);
    }

    public void WriteLog(string m) => Program.Log(m);
}

internal static class RadioUpdate
{
    public static SiaGlobe.UI.Kit.Updates.SiaSetupLaunchResult TryOpen()
        => SiaGlobe.UI.Kit.Updates.SiaSetupLauncher.TryLaunch(AppContext.BaseDirectory, "SiaSetup.exe");
}

internal sealed class ClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
}
