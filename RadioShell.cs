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
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Composition;
using SiaGlobe.UI.Kit.Contracts;
using SiaGlobe.UI.Kit.Windows;
using SiaRadioPlayer.Models;
using SiaRadioPlayer.Services;
using SiaRadioPlayer.Services.Audio;

namespace SiaRadioPlayer;
public partial class App : Application
{
    internal static bool IsShuttingDown; private TrayIcon? _tray; private MainWindow? _win;
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    internal static WindowIcon? Icon() { try { using var raw = typeof(App).Assembly.GetManifestResourceStream("SiaRadioPlayer.icon.ico"); if (raw is null) return null; var ms = new MemoryStream(); raw.CopyTo(ms); ms.Position = 0; return new WindowIcon(ms); } catch { return null; } }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown; string dir = AppContext.BaseDirectory; var host = new RadioHost(Path.Combine(dir, "lang")); var asm = typeof(App).Assembly; string mr = asm.GetManifestResourceNames().Single(n => n.EndsWith("ui.manifest.json", StringComparison.Ordinal)); string json; using (var s = asm.GetManifestResourceStream(mr)!) using (var r = new StreamReader(s, Encoding.UTF8)) json = r.ReadToEnd(); var rt = SiaUiBootstrap.Use(SiaManifestLoader.Load(json), host, Path.Combine(dir, "ui.json"), Path.Combine(dir, "config.json")); rt.ApplyToApplication(); var icon = Icon(); _win = new MainWindow(rt, host); if (icon is not null) _win.Icon = icon; desktop.MainWindow = _win; var menu = new NativeMenu(); var open = new NativeMenuItem(host["tray.open"]); open.Click += (_, _) => ShowWindow(); menu.Add(open); menu.Add(new NativeMenuItemSeparator()); var exit = new NativeMenuItem(host["tray.exit"]); exit.Click += (_, _) => { IsShuttingDown = true; desktop.Shutdown(); }; menu.Add(exit); _tray = new TrayIcon { Icon = icon, ToolTipText = host["tray.tooltip"], Menu = menu, IsVisible = true }; _tray.Clicked += (_, _) => ShowWindow(); var icons = new TrayIcons(); TrayIcon.SetIcons(this, icons); icons.Add(_tray); _win.Show(); desktop.Exit += (_, _) => { _win?.StopWork(); _tray?.Dispose(); };
        }
        base.OnFrameworkInitializationCompleted();
    }
    internal void ShowWindow() { if (_win is null) return; if (!_win.IsVisible) _win.Show(); _win.WindowState = WindowState.Normal; _win.WindowState = WindowState.Maximized; _win.Activate(); }
}
public sealed class RadioHost : ISiaProgramHost
{
    private readonly Dictionary<string, Dictionary<string, string>> _t = new(StringComparer.OrdinalIgnoreCase); private string _l = "ru";
    public RadioHost(string dir) { foreach (var c in new[] { "ru", "en", "zh" }) { string p = Path.Combine(dir, c + ".json"); if (!File.Exists(p)) continue; try { using var d = JsonDocument.Parse(File.ReadAllText(p)); var t = new Dictionary<string, string>(); foreach (var x in d.RootElement.GetProperty("strings").EnumerateObject()) t[x.Name] = x.Value.GetString() ?? x.Name; _t[c] = t; } catch { } } }
    public string this[string k] { get { if (_t.TryGetValue(_l, out var t) && t.TryGetValue(k, out var v)) return v; if (_t.TryGetValue("ru", out var r) && r.TryGetValue(k, out var f)) return f; return k; } }
    public string ApplicationId => "SiaRadioPlayer"; public string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.68";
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
    public string BuildTime => "—"; public string BookNumber => "SiaRadioPlayer"; public string GetText(string k) => this[k]; public string FormatText(string k, params object[] a) { try { return string.Format(CultureInfo.InvariantCulture, this[k], a); } catch { return this[k]; } }
    public void SetLanguage(string l) { l = (l ?? "").ToLowerInvariant(); if (_t.ContainsKey(l)) _l = l; } public string PipeName => "sia.radioplayer"; public int CommandCount => 0; public event Action<int>? CommandCountChanged { add { } remove { } }
    public string? ExecuteCommand(string cmd) { if (cmd != SiaBuiltInCommands.UpdatesCheck) return null; return RadioUpdate.TryOpen() ? this["settings.update_started"] : this["settings.update_missing"]; }
    public void WriteLog(string m) => Program.Log(m);
}
internal static class RadioUpdate { public static bool TryOpen() { try { string a = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar); string root = Directory.GetParent(a)?.FullName ?? a; string setup = Path.Combine(root, "SiaSetup-Utils-User.exe"); if (!File.Exists(setup)) return false; System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup) { WorkingDirectory = root, UseShellExecute = true }); return true; } catch { return false; } } }
internal sealed class ClientFactory : IHttpClientFactory { public HttpClient CreateClient(string name) => new HttpClient { Timeout = TimeSpan.FromSeconds(30) }; }
public sealed class MainWindow : SiaShellWindow
{
    private readonly RadioHost _host; private readonly RadioAudioPlayer _audio; private readonly ComboBox _stations = new() { MinWidth = 620, FontSize = 17 }; private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Value = 70, Width = 420 }; private readonly TextBlock _status = new(), _hint = new(); private readonly Button _play = new(), _stop = new(), _pause = new(); private List<Station> _list = new(); private System.Net.HttpListener? _http;
    public MainWindow(SiaUiRuntime rt, RadioHost host) : base(rt)
    {
        _host = host; Width = 1180; Height = 860; MinWidth = 940; MinHeight = 680; _audio = new RadioAudioPlayer(new FileLogger(), new ClientFactory()); Body = BuildBody(); _play.Click += async (_, _) => await PlaySelected(); _stop.Click += (_, _) => { _audio.Stop(); _hint.Text = _host["main.stopped"]; }; _pause.Click += (_, _) => { _audio.Pause(); _hint.Text = _host["main.paused"]; }; _volume.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) _audio.SetVolume((int)_volume.Value); }; _audio.Error += (_, m) => Dispatcher.UIThread.Post(() => _hint.Text = m); Opened += (_, _) => { ApplyTexts(); Reload(); StartApi(); }; Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
    }
    protected override void OnRuntimeChanged() { base.OnRuntimeChanged(); ApplyTexts(); }
    private Control BuildBody()
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 24), Spacing = 12 }; root.Children.Add(new TextBlock { Text = "SiaRadioPlayer", FontSize = 30, FontWeight = Avalonia.Media.FontWeight.Bold }); _status.FontSize = 20; _status.TextWrapping = Avalonia.Media.TextWrapping.Wrap; _hint.FontSize = 17; _hint.TextWrapping = Avalonia.Media.TextWrapping.Wrap; root.Children.Add(_status); root.Children.Add(_stations); var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 }; foreach (var b in new[] { _play, _stop, _pause }) { b.Padding = new Thickness(22, 12); b.FontSize = 18; row.Children.Add(b); } _play.Classes.Add("primary"); _stop.Classes.Add("soft"); _pause.Classes.Add("soft"); root.Children.Add(row); root.Children.Add(_volume); root.Children.Add(_hint); return new ScrollViewer { Content = root, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }
    private void ApplyTexts() { _play.Content = _host["main.play"]; _stop.Content = _host["main.stop"]; _pause.Content = _host["main.pause"]; _hint.Text = _host["main.ready"]; }
    private void Reload() { try { _list = new TextStationRepository(new FileLogger()).Load().ToList(); _stations.ItemsSource = _list.Select((s, i) => $"{s.FavoriteMark} {s.Name} · {s.Genre}").ToList(); if (_list.Count > 0) _stations.SelectedIndex = 0; _status.Text = string.Join(" · ", _list.Take(3).Select(s => s.Name)); } catch (Exception ex) { _hint.Text = ex.Message; } }
    private async Task PlaySelected() { if (_stations.SelectedIndex < 0 || _stations.SelectedIndex >= _list.Count) return; var s = _list[_stations.SelectedIndex]; _hint.Text = _host.FormatText("main.connecting_fmt", s.Name); bool ok = await _audio.PlayAsync(s, (int)_volume.Value); _hint.Text = ok ? _host.FormatText("main.playing_fmt", s.Name) : (_audio.LastError ?? _host["main.play_failed"]); _status.Text = s.Name; }
    private void StartApi() { try { _http = new System.Net.HttpListener(); _http.Prefixes.Add("http://127.0.0.1:48893/"); _http.Start(); _ = Task.Run(ApiLoopAsync); } catch { _http = null; } }
    private async Task ApiLoopAsync()
    {
        while (_http is { IsListening: true })
        {
            System.Net.HttpListenerContext ctx; try { ctx = await _http.GetContextAsync(); } catch { break; }
            try { string path = ctx.Request.Url?.AbsolutePath ?? "/"; string body = "{\"ok\":false}"; int code = 404; if (path == "/api/version") { body = new JsonObject { ["program"] = "SiaRadioPlayer", ["version"] = _host.Version, ["stations"] = _list.Count }.ToJsonString(); code = 200; } else if (path == "/api/shot") { string pathOut = ctx.Request.QueryString["out"] ?? ""; body = Dispatcher.UIThread.InvokeAsync(() => Shot(pathOut)).GetAwaiter().GetResult().ToJsonString(); code = 200; } byte[] b = Encoding.UTF8.GetBytes(body); ctx.Response.StatusCode = code; ctx.Response.ContentType = "application/json; charset=utf-8"; await ctx.Response.OutputStream.WriteAsync(b); ctx.Response.Close(); } catch { try { ctx.Response.Close(); } catch { } }
        }
    }
    private JsonObject Shot(string path) { try { int w = Math.Max(1, (int)Math.Ceiling(Bounds.Width)), h = Math.Max(1, (int)Math.Ceiling(Bounds.Height)); using var bmp = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96)); bmp.Render(this); string full = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); bmp.Save(full); return new JsonObject { ["ok"] = true, ["path"] = full }; } catch (Exception ex) { return new JsonObject { ["ok"] = false, ["error"] = ex.Message }; } }
    public void StopWork() { try { _http?.Stop(); } catch { } _audio.Dispose(); }
}
