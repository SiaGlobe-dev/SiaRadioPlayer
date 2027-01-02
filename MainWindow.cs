/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Windows;
using SiaRadioPlayer.Models;
using SiaRadioPlayer.Services;
using SiaRadioPlayer.Services.Audio;
using SiaRadioPlayer.Views;

namespace SiaRadioPlayer;

/// <summary>
/// Прежний экран SiaRadioPlayer: две живые колонки МУЗЫКА/ЭФИР, избранное,
/// громкость плеера и Windows, индикатор уровня, буфер и автозапуск станции.
/// </summary>
public sealed class MainWindow : SiaShellWindow
{
    private const string MusicGenre = "Музыка";
    private const string AirGenre = "Эфир";

    private readonly RadioHost _host;
    private readonly RadioAudioPlayer _audio;
    private readonly FileFavorites _favorites;
    private readonly ISystemVolume _system;
    private readonly string _configPath;
    private readonly System.Net.Http.HttpClient _deviceHttp = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly List<Station> _stations = new();
    private readonly Dictionary<string, Dictionary<string, string>> _stationNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Bitmap?> _covers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Border> _rowCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _rowStars = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action<RadioPalette>> _painters = new();
    private readonly StackPanel _musicPanel = new();
    private readonly StackPanel _airPanel = new();
    private readonly LegacyVolumeSlider _playerVolume;
    private readonly LegacyVolumeSlider _systemVolume;
    private readonly TextBlock _currentName = new(), _currentStar = new(), _statusText = new(), _outputDevice = new();
    private readonly TextBlock _listenIcon = new(), _listenLabel = new(), _stopIcon = new(), _stopLabel = new();
    private readonly TextBlock _musicTitle = new(), _airTitle = new();
    private readonly TextBlock _autostartLabel = new(), _autostartGlyph = new();
    private readonly Border _autostartBox = new();
    private readonly Border _levelTrack = new(), _levelFill = new();
    private readonly Border _bufferTrack = new(), _bufferFill = new();
    private readonly TextBlock _levelNumber = new();
    private readonly Button _listenButton = new(), _stopButton = new();
    private RadioPalette _palette;
    private DispatcherTimer? _meters;
    private DispatcherTimer? _deviceWatch;
    private System.Net.HttpListener? _http;
    private Station? _selected;
    private bool _paused, _busy, _autostart;
    private bool _deviceQueryBusy;
    private bool _started;
    private int _openedCount;
    private int _playerValue = 100;
    private int _initialSystemValue = 50;
    private string _lastStationId = "";

    public MainWindow(SiaUiRuntime runtime, RadioHost host) : base(runtime)
    {
        _host = host;
        _configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        _audio = new RadioAudioPlayer(new FileLogger(), new ClientFactory());
        _favorites = new FileFavorites(new FileLogger());
        _system = new WindowsSystemVolume(new FileLogger());
        LoadStationNames();
        ReadSettings();
        _palette = RadioPalette.For(runtime.State.ThemeId);
        _playerVolume = new LegacyVolumeSlider(host["radio.player_volume"], true, _playerValue);
        _systemVolume = new LegacyVolumeSlider(host["radio.system_volume"], false, _initialSystemValue);

        // Верхняя панель — штатная шапка SiaGlobe.UI.Kit. Нижняя полоса радио живёт в старом теле окна.
        FooterBorder.IsVisible = false;
        Width = 1540;
        Height = 960;
        MinWidth = 1080;
        MinHeight = 740;
        Body = BuildBody();
        _playerVolume.ApplyTheme(_palette);
        _systemVolume.ApplyTheme(_palette);
        ApplyTexts();
        WireAudio();

        _playerVolume.ValueChanged += value =>
        {
            ApplyPlayerVolume(value);
        };
        _systemVolume.ValueChanged += ApplySystemVolume;
        _listenButton.Click += async (_, _) => await OnPrimaryClick();
        _stopButton.Click += (_, _) => _audio.Stop();
        _currentStar.PointerPressed += (_, e) =>
        {
            if (_selected is not null && e.GetCurrentPoint(_currentStar).Properties.IsLeftButtonPressed)
            {
                ToggleFavorite(_selected);
                e.Handled = true;
            }
        };

        Opened += (_, _) =>
        {
            _openedCount++;
            if (!_started) PrepareStartup();
        };
        Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
    }

    /// <summary>
    /// Одноразовый запуск радио: работает и когда окно не показывается из-за start_in_tray.
    /// Повторное разворачивание из трея сюда уже не попадает.
    /// </summary>
    internal void PrepareStartup()
    {
        if (_started) return;
        _started = true;
        if (Runtime.State.OpenMaximized && IsVisible) WindowState = WindowState.Maximized;
        LoadStations();
        StartApi();
        _meters = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _meters.Tick += (_, _) => UpdateMeters();
        _meters.Start();
        _deviceWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _deviceWatch.Tick += (_, _) => _ = RefreshOutputDeviceAsync();
        _deviceWatch.Start();
        _ = RefreshOutputDeviceAsync();
    }

    protected override void OnRuntimeChanged()
    {
        base.OnRuntimeChanged();
        _palette = RadioPalette.For(Runtime.State.ThemeId);
        foreach (var paint in _painters) paint(_palette);
        _playerVolume.ApplyTheme(_palette);
        _systemVolume.ApplyTheme(_palette);
        PopulateLists();
        UpdateHeaderState();
        UpdateAutostartCheck();
        ApplyTexts();
        UpdateLocalizedStatus();
    }

    private void Paint(Action<RadioPalette> apply)
    {
        _painters.Add(apply);
        apply(_palette);
    }

    private void LoadStationNames()
    {
        foreach (string code in new[] { "en", "zh" })
        {
            string path = Path.Combine(AppContext.BaseDirectory, "lang", "stations." + code + ".json");
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in doc.RootElement.EnumerateObject())
                    if (item.Value.ValueKind == JsonValueKind.String && item.Value.GetString() is { Length: > 0 } text) map[item.Name] = text;
                _stationNames[code] = map;
            }
            catch (Exception ex) { Program.Log("radio: названия станций " + code + " — " + ex.Message); }
        }
    }

    private string StationDisplayName(string? id, string? original)
    {
        string language = Runtime.State.Language ?? "ru";
        if (!string.IsNullOrWhiteSpace(id) && _stationNames.TryGetValue(language, out var map) && map.TryGetValue(id, out var localized))
            return localized;
        return original ?? "";
    }

    private string StationDisplayName(Station? station)
        => station is null ? "" : StationDisplayName(station.Id, station.Name);

    private void UpdateLocalizedStatus()
    {
        if (_busy) return;
        string name = StationDisplayName(_audio.CurrentStationId, _audio.CurrentStationName ?? _selected?.Name);
        if (_audio.IsPlaying) _statusText.Text = _host.FormatText("main.playing_fmt", name);
        else if (_paused) _statusText.Text = _host.FormatText("radio.paused_fmt", name);
        else _statusText.Text = _host["radio.choose"];
    }

    private void ReadSettings()
    {
        _autostart = true;
        _playerValue = 100;
        _lastStationId = "";
        try
        {
            if (!File.Exists(_configPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_configPath));
            var r = doc.RootElement;
            if (r.TryGetProperty("autostart", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False) _autostart = a.GetBoolean();
            if (r.TryGetProperty("volume", out var v) && v.TryGetInt32(out int volume)) _playerValue = Math.Clamp(volume, 0, 100);
            if (r.TryGetProperty("last_station", out var s)) _lastStationId = s.GetString() ?? "";
        }
        catch (Exception ex) { Program.Log("настройки радио: " + ex.Message); }
    }

    private void SaveSetting(string key, JsonNode? value)
    {
        try
        {
            JsonObject cfg = File.Exists(_configPath) && JsonNode.Parse(File.ReadAllText(_configPath)) is JsonObject obj ? obj : new JsonObject();
            cfg[key] = value;
            File.WriteAllText(_configPath, cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch (Exception ex) { Program.Log("сохранение настройки радио " + key + ": " + ex.Message); }
    }

    // ───────────────────────────── штатная шапка Kit и прежнее тело радио ─────────────────────────────

    private Control BuildBody()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Paint(p => root.Background = p.PageBg);
        var workspace = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8,
            Margin = new Thickness(22, 8, 22, 8)
        };
        var top = BuildCurrentStationBar();
        Grid.SetRow(top, 0);
        var columns = BuildColumns();
        Grid.SetRow(columns, 1);
        workspace.Children.Add(top);
        workspace.Children.Add(columns);
        Grid.SetRow(workspace, 0);
        var bottom = BuildStatusBar();
        Grid.SetRow(bottom, 1);
        root.Children.Add(workspace);
        root.Children.Add(bottom);
        return root;
    }

    private Control BuildCurrentStationBar()
    {
        var bar = new Grid { Height = 46 };
        _currentStar.Text = "★";
        _currentStar.FontFamily = new FontFamily("Segoe UI Symbol");
        _currentStar.FontSize = 22;
        _currentStar.VerticalAlignment = VerticalAlignment.Center;
        _currentStar.Cursor = new Cursor(StandardCursorType.Hand);
        _currentStar.Foreground = _palette.StarOff;
        _currentStar.Margin = new Thickness(2, 0, 0, 0);
        _currentName.FontSize = 24;
        _currentName.FontWeight = FontWeight.Bold;
        Paint(p => _currentName.Foreground = p.Text);
        _currentName.VerticalAlignment = VerticalAlignment.Center;
        _currentName.TextTrimming = TextTrimming.CharacterEllipsis;
        var station = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        station.Children.Add(_currentStar);
        station.Children.Add(_currentName);

        // Временно, для проверки: обычным текстом по центру строки — фактическое устройство вывода звука.
        _outputDevice.Text = "—";
        _outputDevice.FontSize = 16;
        _outputDevice.FontWeight = FontWeight.Normal;
        Paint(p => _outputDevice.Foreground = p.Text);
        _outputDevice.HorizontalAlignment = HorizontalAlignment.Center;
        _outputDevice.TextAlignment = TextAlignment.Center;
        _outputDevice.VerticalAlignment = VerticalAlignment.Center;
        _outputDevice.TextTrimming = TextTrimming.CharacterEllipsis;
        _outputDevice.MaxWidth = 510;
        _outputDevice.Margin = new Thickness(16, 0, 16, 0);

        _listenIcon.FontFamily = new FontFamily("Segoe UI Symbol");
        _listenIcon.FontSize = 17;
        Paint(p => _listenIcon.Foreground = p.PlayFg);
        _listenIcon.VerticalAlignment = VerticalAlignment.Center;
        _listenLabel.FontSize = 19;
        _listenLabel.FontWeight = FontWeight.Bold;
        Paint(p => _listenLabel.Foreground = p.PlayFg);
        _listenLabel.VerticalAlignment = VerticalAlignment.Center;
        _listenLabel.Margin = new Thickness(8, 0, 0, 0);
        var listenContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        listenContent.Children.Add(_listenIcon);
        listenContent.Children.Add(_listenLabel);
        _listenButton.Content = listenContent;
        StyleTransportButton(_listenButton, 196);
        Paint(p => ApplyTransportPalette(_listenButton, "radioTransportPlay", p.PlayBg, p.PlayHoverBg, p.PlayPressedBg, p.ButtonRadius));

        var stopContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _stopIcon.Text = "■";
        _stopIcon.FontFamily = new FontFamily("Segoe UI Symbol");
        _stopIcon.FontSize = 17;
        _stopIcon.VerticalAlignment = VerticalAlignment.Center;
        _stopLabel.Text = _host["main.stop"];
        _stopLabel.FontSize = 19;
        _stopLabel.FontWeight = FontWeight.Bold;
        _stopLabel.VerticalAlignment = VerticalAlignment.Center;
        _stopLabel.Margin = new Thickness(8, 0, 0, 0);
        Paint(p =>
        {
            _stopIcon.Foreground = p.StopFg;
            _stopLabel.Foreground = p.StopFg;
            ApplyTransportPalette(_stopButton, "radioTransportStop", p.StopBg, p.StopHoverBg, p.StopPressedBg, p.ButtonRadius);
        });
        stopContent.Children.Add(_stopIcon);
        stopContent.Children.Add(_stopLabel);
        _stopButton.Content = stopContent;
        StyleTransportButton(_stopButton, 146);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(_listenButton);
        actions.Children.Add(_stopButton);
        bar.Children.Add(station);
        bar.Children.Add(_outputDevice);
        bar.Children.Add(actions);
        return bar;
    }

    private async Task RefreshOutputDeviceAsync()
    {
        if (_deviceQueryBusy) return;
        _deviceQueryBusy = true;
        try
        {
            // Радио играет в виртуальный кабель, а SiaVolumeControl (авторегулятор)
            // фактически выдаёт звук на свой выход forwardDevice. Спрашиваем его живое состояние.
            string defaultDevice = await Task.Run(() => _system.DeviceName);
            string device = defaultDevice;
            string? target = null;
            try
            {
                using var response = await _deviceHttp.GetAsync("http://127.0.0.1:48894/api/state");
                if (response.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    var r = doc.RootElement;
                    bool running = r.TryGetProperty("running", out var rv) && rv.ValueKind == JsonValueKind.True;
                    string cable = r.TryGetProperty("outputDevice", out var od) ? od.GetString() ?? "" : "";
                    string forward = r.TryGetProperty("forwardDevice", out var fd) ? fd.GetString() ?? "" : "";
                    string error = r.TryGetProperty("error", out var er) ? er.GetString() ?? "" : "";
                    if (running && error.Length == 0 && forward.Length > 0 && cable.Length > 0 &&
                        string.Equals(defaultDevice, cable, StringComparison.OrdinalIgnoreCase))
                    {
                        device = forward;
                        target = forward;
                    }
                }
            }
            catch { }
            // Только адресация правого регулятора: аудиомаршрут, кабель и движок не меняются.
            _system.SelectTarget(target);
            _outputDevice.Text = string.IsNullOrWhiteSpace(device) ? "—" : device;
            int actualVolume = await Task.Run(() => _system.Get());
            if (actualVolume >= 0 && !_systemVolume.IsDragging) _systemVolume.SetValueSilent(actualVolume);
        }
        catch { _outputDevice.Text = "—"; }
        finally { _deviceQueryBusy = false; }
    }

    private static void StyleTransportButton(Button button, double width)
    {
        button.Width = width;
        button.Height = 44;
        button.Padding = new Thickness(0);
        button.BorderThickness = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.Cursor = new Cursor(StandardCursorType.Hand);
        button.PointerEntered += (_, _) => button.Classes.Set("radioHover", true);
        button.PointerExited += (_, _) =>
        {
            button.Classes.Set("radioHover", false);
            button.Classes.Set("radioPressed", false);
        };
        button.AddHandler(InputElement.PointerPressedEvent,
            (object? sender, PointerPressedEventArgs args) => button.Classes.Set("radioPressed", true), RoutingStrategies.Tunnel, true);
        button.AddHandler(InputElement.PointerReleasedEvent,
            (object? sender, PointerReleasedEventArgs args) => button.Classes.Set("radioPressed", false), RoutingStrategies.Tunnel, true);
        button.PointerCaptureLost += (_, _) => button.Classes.Set("radioPressed", false);
    }

    /// <summary>
    /// Цветные кнопки транспорта не используют общий hover Kit с бледной акцентной подложкой:
    /// при наведении и нажатии их заливка лишь немного темнеет, а оттенок остаётся прежним.
    /// </summary>
    private static void ApplyTransportPalette(Button button, string cls, IBrush normal, IBrush hover, IBrush pressed, double radius)
    {
        button.Background = normal;
        button.BorderBrush = normal;
        button.CornerRadius = new CornerRadius(radius);
        button.Classes.Set(cls, true);
        button.Styles.Clear();
        void AddState(string state, IBrush fill)
        {
            var style = new Style(x => x.OfType<Button>().Class(cls).Class(state).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"));
            style.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, fill));
            style.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, fill));
            button.Styles.Add(style);
        }
        AddState("radioHover", hover);
        AddState("radioPressed", pressed);
    }

    private Control BuildColumns()
    {
        var columns = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,20,*,4,76,8,76,18,18"),
            RowDefinitions = new RowDefinitions("40,*"), RowSpacing = 7
        };
        columns.Children.Add(BuildColumnTitle(_musicTitle, 0, p => p.MusicBg, p => p.MusicFg));
        columns.Children.Add(BuildColumnTitle(_airTitle, 2, p => p.AirBg, p => p.AirFg));
        var musicScroll = new ScrollViewer
        {
            Content = _musicPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Brushes.Transparent
        };
        Grid.SetRow(musicScroll, 1); Grid.SetColumn(musicScroll, 0);
        var airScroll = new ScrollViewer
        {
            Content = _airPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Brushes.Transparent
        };
        Grid.SetRow(airScroll, 1); Grid.SetColumn(airScroll, 2);
        columns.Children.Add(musicScroll);
        columns.Children.Add(airScroll);

        Grid.SetColumn(_playerVolume, 4); Grid.SetRowSpan(_playerVolume, 2);
        Grid.SetColumn(_systemVolume, 6); Grid.SetRowSpan(_systemVolume, 2);
        columns.Children.Add(_playerVolume);
        columns.Children.Add(_systemVolume);

        _levelFill.CornerRadius = new CornerRadius(9);
        _levelFill.HorizontalAlignment = HorizontalAlignment.Stretch;
        _levelFill.VerticalAlignment = VerticalAlignment.Bottom;
        _levelFill.Height = 0;
        _levelTrack.Width = 18;
        _levelTrack.CornerRadius = new CornerRadius(9);
        _levelTrack.HorizontalAlignment = HorizontalAlignment.Center;
        _levelTrack.VerticalAlignment = VerticalAlignment.Stretch;
        _levelTrack.ClipToBounds = true;
        _levelTrack.Child = _levelFill;
        ToolTip.SetTip(_levelTrack, _host["radio.level"]);
        _levelNumber.Text = "0";
        _levelNumber.FontSize = 18;
        _levelNumber.FontWeight = FontWeight.Bold;
        Paint(p => _levelFill.Background = p.LevelFill);
        Paint(p => _levelTrack.Background = p.LevelBg);
        Paint(p => _levelNumber.Foreground = p.LevelText);
        _levelNumber.HorizontalAlignment = HorizontalAlignment.Center;
        _levelNumber.TextAlignment = TextAlignment.Center;
        _levelNumber.Margin = new Thickness(0, 6, 0, 0);
        var meter = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        meter.Children.Add(_levelTrack);
        Grid.SetRow(_levelNumber, 1);
        meter.Children.Add(_levelNumber);
        Grid.SetColumn(meter, 8);
        Grid.SetRowSpan(meter, 2);
        columns.Children.Add(meter);
        return columns;
    }

    private Border BuildColumnTitle(TextBlock title, int column, Func<RadioPalette, IBrush> background, Func<RadioPalette, IBrush> foreground)
    {
        var bar = new Border
        {
            Height = 40,
            Child = title
        };
        Paint(p =>
        {
            bar.Background = background(p);
            bar.CornerRadius = new CornerRadius(p.HeaderRadius);
        });
        title.FontSize = 20;
        title.FontWeight = FontWeight.Bold;
        Paint(p => title.Foreground = foreground(p));
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextAlignment = TextAlignment.Center;
        Grid.SetColumn(bar, column);
        return bar;
    }

    private Control BuildStatusBar()
    {
        var bar = new Border { Padding = new Thickness(22, 6, 22, 8) };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 0 };
        _autostartBox.Width = 24;
        _autostartBox.Height = 24;
        Paint(p => _autostartBox.CornerRadius = new CornerRadius(p.CheckRadius));
        _autostartBox.BorderThickness = new Thickness(1.5);
        _autostartBox.VerticalAlignment = VerticalAlignment.Center;
        _autostartBox.Cursor = new Cursor(StandardCursorType.Hand);
        _autostartGlyph.FontSize = 17;
        _autostartGlyph.FontWeight = FontWeight.Bold;
        _autostartGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _autostartGlyph.VerticalAlignment = VerticalAlignment.Center;
        _autostartBox.Child = _autostartGlyph;
        _autostartLabel.FontSize = 18;
        Paint(p => _autostartLabel.Foreground = p.Text);
        _autostartLabel.VerticalAlignment = VerticalAlignment.Center;
        _autostartLabel.Margin = new Thickness(12, 0, 0, 0);
        var auto = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
        auto.Children.Add(_autostartBox);
        auto.Children.Add(_autostartLabel);
        auto.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(auto).Properties.IsLeftButtonPressed) return;
            _autostart = !_autostart;
            SaveSetting("autostart", _autostart);
            UpdateAutostartCheck();
            e.Handled = true;
        };
        Grid.SetColumn(auto, 0);
        _statusText.FontSize = 17;
        Paint(p => _statusText.Foreground = p.Muted);
        _statusText.VerticalAlignment = VerticalAlignment.Center;
        _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
        _statusText.Margin = new Thickness(0, 0, 18, 0);
        _statusText.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_statusText, 2);

        _bufferTrack.Width = 220;
        _bufferTrack.Height = 10;
        _bufferTrack.CornerRadius = new CornerRadius(5);
        _bufferTrack.ClipToBounds = true;
        _bufferTrack.VerticalAlignment = VerticalAlignment.Center;
        _bufferTrack.HorizontalAlignment = HorizontalAlignment.Right;
        _bufferFill.CornerRadius = new CornerRadius(5);
        _bufferFill.HorizontalAlignment = HorizontalAlignment.Left;
        _bufferFill.Width = 0;
        _bufferFill.Height = 10;
        _bufferTrack.Child = _bufferFill;
        Paint(p =>
        {
            _bufferTrack.Background = p.ProgressTrack;
            _bufferFill.Background = p.ProgressFill;
            _bufferTrack.CornerRadius = new CornerRadius(p.CheckRadius);
            _bufferFill.CornerRadius = new CornerRadius(p.CheckRadius);
        });
        ToolTip.SetTip(_bufferTrack, _host["radio.buffer"]);
        Grid.SetColumn(_bufferTrack, 3);
        grid.Children.Add(auto);
        grid.Children.Add(_statusText);
        grid.Children.Add(_bufferTrack);
        bar.Child = grid;
        return bar;
    }

    private void UpdateAutostartCheck()
    {
        _autostartGlyph.Text = _autostart ? "✓" : "";
        _autostartGlyph.Foreground = _palette.CheckGlyph;
        _autostartBox.Background = _autostart ? _palette.ControlBlue : _palette.PanelBg;
        _autostartBox.BorderBrush = _autostart ? _palette.ControlBlue : _palette.CheckOffBorder;
    }

    private void ApplyTexts()
    {
        _musicTitle.Text = _host["radio.music"];
        _airTitle.Text = _host["radio.air"];
        _stopLabel.Text = _host["main.stop"];
        _autostartLabel.Text = _host["radio.autostart"];
        _playerVolume?.SetLabel(_host["radio.player_volume"]);
        _systemVolume?.SetLabel(_host["radio.system_volume"]);
        if (_listenButton.Content is not null) UpdateTransport();
        if (string.IsNullOrWhiteSpace(_statusText.Text)) _statusText.Text = _host["radio.choose"];
    }

    // ───────────────────────────── станции и избранное ─────────────────────────────

    private void LoadStations()
    {
        try
        {
            var loaded = new TextStationRepository(new FileLogger()).Load();
            _stations.Clear();
            foreach (var station in loaded)
            {
                station.IsFavorite = _favorites.Contains(station.Id);
                _stations.Add(station);
            }
            _selected = _stations.FirstOrDefault(s => string.Equals(s.Id, _lastStationId, StringComparison.OrdinalIgnoreCase))
                        ?? _stations.FirstOrDefault(s => s.IsFavorite)
                        ?? _stations.FirstOrDefault();
            PopulateLists();
            UpdateHeaderState();
            UpdateTransport();
            UpdateAutostartCheck();
            if (_autostart && !string.IsNullOrWhiteSpace(_lastStationId) && _selected is not null && string.Equals(_selected.Id, _lastStationId, StringComparison.OrdinalIgnoreCase))
                _ = PlayCurrentAsync();
        }
        catch (Exception ex)
        {
            Program.Log("radio: загрузка станций — " + ex);
            _statusText.Text = ex.Message;
        }
    }

    private void PopulateLists()
    {
        _musicPanel.Children.Clear();
        _airPanel.Children.Clear();
        _rowCards.Clear();
        _rowStars.Clear();
        foreach (var station in _stations.OrderByDescending(s => s.IsFavorite))
        {
            bool air = string.Equals(station.Genre, AirGenre, StringComparison.OrdinalIgnoreCase);
            var row = BuildStationRow(station);
            (air ? _airPanel : _musicPanel).Children.Add(row);
            _rowCards[station.Id] = row;
        }
        UpdateRowStyles();
    }

    private Border BuildStationRow(Station station)
    {
        string shownName = StationDisplayName(station);
        var row = new Border
        {
            Height = 74, CornerRadius = new CornerRadius(_palette.RowRadius), BorderThickness = new Thickness(_palette.RowBorder),
            BorderBrush = _palette.Border, Background = _palette.PanelBg, Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 0, 0, 7), Cursor = new Cursor(StandardCursorType.Hand)
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        var star = new TextBlock
        {
            Text = "★", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, Width = 24, Cursor = new Cursor(StandardCursorType.Hand)
        };
        star.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(star).Properties.IsLeftButtonPressed) return;
            ToggleFavorite(station);
            e.Handled = true;
        };
        ToolTip.SetTip(star, _host[station.IsFavorite ? "radio.favorite_remove" : "radio.favorite_add"]);
        Grid.SetColumn(star, 0);
        var cover = new Border
        {
            Width = 50, Height = 50, CornerRadius = new CornerRadius(6), ClipToBounds = true,
            Background = _palette.CoverBg, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 14, 0)
        };
        var bitmap = CoverBitmap(station);
        if (bitmap is not null)
            cover.Child = new Image { Source = bitmap, Stretch = Stretch.Uniform };
        else
            cover.Child = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(shownName) ? "♪" : shownName[..1].ToUpperInvariant(),
                FontSize = 24, FontWeight = FontWeight.Bold, Foreground = _palette.CoverText,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        Grid.SetColumn(cover, 1);
        var name = new TextBlock
        {
            Text = shownName, FontSize = 20, FontWeight = FontWeight.Medium, Foreground = _palette.Text,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetColumn(name, 2);
        grid.Children.Add(star);
        grid.Children.Add(cover);
        grid.Children.Add(name);
        row.Child = grid;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            SelectStation(station);
            e.Handled = true;
        };
        _rowStars[station.Id] = star;
        return row;
    }

    private Bitmap? CoverBitmap(Station station)
    {
        if (_covers.TryGetValue(station.Id, out var cached)) return cached;
        Bitmap? bitmap = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(station.Cover))
            {
                string path = Path.Combine(AppContext.BaseDirectory, station.Cover.Replace('\\', Path.DirectorySeparatorChar));
                if (File.Exists(path)) bitmap = new Bitmap(path);
            }
        }
        catch (Exception ex) { Program.Log("radio: обложка «" + station.Name + "» — " + ex.Message); }
        _covers[station.Id] = bitmap;
        return bitmap;
    }

    private void UpdateRowStyles()
    {
        foreach (var station in _stations)
        {
            if (!_rowCards.TryGetValue(station.Id, out var row)) continue;
            bool selected = _selected is not null && string.Equals(station.Id, _selected.Id, StringComparison.OrdinalIgnoreCase);
            row.Background = selected ? _palette.SelectedBg : _palette.PanelBg;
            row.BorderBrush = selected ? _palette.SelectedBorder : _palette.Border;
            row.BorderThickness = new Thickness(selected ? _palette.SelectedBorderThickness : _palette.RowBorder);
            if (_rowStars.TryGetValue(station.Id, out var star))
                star.Foreground = station.IsFavorite ? _palette.StarOn : _palette.StarOff;
        }
    }

    private void UpdateHeaderState()
    {
        _currentName.Text = _selected is null ? "—" : StationDisplayName(_selected);
        _currentStar.Foreground = _selected?.IsFavorite == true ? _palette.StarOn : _palette.StarOff;
        _currentStar.IsVisible = _selected is not null;
    }

    private void ToggleFavorite(Station station)
    {
        try
        {
            bool added = _favorites.Toggle(station);
            station.IsFavorite = added;
            PopulateLists();
            UpdateHeaderState();
        }
        catch (Exception ex)
        {
            Program.Log("radio: избранное — " + ex.Message);
            _statusText.Text = ex.Message;
        }
    }

    private void SelectStation(Station station)
    {
        if (_busy || _selected is not null && string.Equals(_selected.Id, station.Id, StringComparison.OrdinalIgnoreCase)) return;
        bool active = _audio.IsPlaying || _paused;
        _selected = station;
        UpdateRowStyles();
        UpdateHeaderState();
        if (active) _ = PlayCurrentAsync();
    }

    // ───────────────────────────── воспроизведение и громкость ─────────────────────────────

    private void WireAudio()
    {
        _audio.Playing += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _paused = false;
            string name = StationDisplayName(_audio.CurrentStationId, _audio.CurrentStationName ?? _selected?.Name);
            _statusText.Text = _host.FormatText("main.playing_fmt", name);
            UpdateTransport();
        });
        _audio.Paused += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _paused = true;
            string name = StationDisplayName(_audio.CurrentStationId, _audio.CurrentStationName ?? _selected?.Name);
            _statusText.Text = _host.FormatText("radio.paused_fmt", name);
            UpdateTransport();
        });
        _audio.Stopped += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _paused = false;
            _statusText.Text = _host["radio.choose"];
            UpdateTransport();
            UpdateMeters();
        });
        _audio.Error += (_, message) => Dispatcher.UIThread.Post(() =>
        {
            _statusText.Text = message;
            UpdateTransport();
        });
    }

    private async Task OnPrimaryClick()
    {
        if (_busy) return;
        if (_audio.IsPlaying) { _audio.Pause(); return; }
        if (_paused) { _audio.Resume(); return; }
        await PlayCurrentAsync();
    }

    private async Task PlayCurrentAsync()
    {
        if (_selected is null || _busy) return;
        var station = _selected;
        _busy = true;
        _listenButton.IsEnabled = false;
        _statusText.Text = _host.FormatText("main.connecting_fmt", StationDisplayName(station));
        _lastStationId = station.Id;
        SaveSetting("last_station", station.Id);
        try
        {
            bool ok = await _audio.PlayAsync(station, _playerValue);
            if (!ok)
            {
                _paused = false;
                _statusText.Text = _audio.LastError ?? _host["main.play_failed"];
            }
        }
        catch (Exception ex)
        {
            _paused = false;
            _statusText.Text = ex.Message;
            Program.Log("radio: запуск станции — " + ex.Message);
        }
        finally
        {
            _busy = false;
            _listenButton.IsEnabled = true;
            UpdateTransport();
        }
    }

    private void UpdateTransport()
    {
        if (_listenLabel is null) return;
        bool playing = _audio.IsPlaying;
        _listenLabel.Text = _host[playing ? "main.pause" : _paused ? "radio.resume" : "main.play"];
        _listenIcon.Text = playing ? "❚❚" : "▶";
    }

    private void ApplyPlayerVolume(int value)
    {
        _playerValue = Math.Clamp(value, 0, 100);
        _playerVolume.SetValueSilent(_playerValue);
        _audio.SetVolume(_playerValue);
        SaveSetting("volume", _playerValue);
    }

    private void ApplySystemVolume(int value)
    {
        int clamped = Math.Clamp(value, 0, 100);
        _systemVolume.SetValueSilent(clamped);
        _ = Task.Run(() => _system.Set(clamped));
    }

    private void UpdateMeters()
    {
        // После старта сетевого потока BASS некоторое время отдаёт состояние Stalled,
        // поэтому кнопка «Пауза» должна следовать за фактическим состоянием канала, а не только за событием Playing.
        UpdateTransport();
        double level = _audio.IsPlaying ? Math.Clamp(_audio.ReadAudioLevel(), 0, 1) : 0;
        int percent = (int)Math.Round(level * 100);
        _levelNumber.Text = percent.ToString();
        _levelFill.Height = percent == 0 ? 0 : Math.Max(4, _levelTrack.Bounds.Height * percent / 100.0);
        float buffer = _audio.IsPlaying || _paused ? Math.Clamp(_audio.ReadBufferLevel(), 0, 1) : 0;
        _bufferFill.Width = _bufferTrack.Bounds.Width * buffer;
    }

    // ───────────────────────────── состояние и встроенная проверка ─────────────────────────────

    private JsonObject BuildState()
    {
        return new JsonObject
        {
            ["program"] = "SiaRadioPlayer", ["version"] = _host.Version, ["mode"] = _host.BuildMode,
            ["theme"] = Runtime.State.ThemeId, ["language"] = Runtime.State.Language,
            ["stations"] = _stations.Count,
            ["music"] = _stations.Count(s => !string.Equals(s.Genre, AirGenre, StringComparison.OrdinalIgnoreCase)),
            ["air"] = _stations.Count(s => string.Equals(s.Genre, AirGenre, StringComparison.OrdinalIgnoreCase)),
            ["favorites"] = _stations.Count(s => s.IsFavorite),
            ["selected"] = _selected?.Name, ["selected_id"] = _selected?.Id,
            ["selected_display"] = StationDisplayName(_selected),
            ["playing"] = _audio.IsPlaying, ["paused"] = _paused,
            ["playing_station"] = _audio.CurrentStationName,
            ["playing_station_display"] = StationDisplayName(_audio.CurrentStationId, _audio.CurrentStationName),
            ["volume"] = _playerValue, ["system_volume"] = _systemVolume.Value,
            ["output_device"] = _outputDevice.Text,
            ["window_visible"] = IsVisible,
            ["window_state"] = WindowState.ToString(),
            ["opened_count"] = _openedCount,
            ["started"] = _started,
            ["system_volume_target"] = _system.TargetDeviceName,
            ["system_default_device"] = _system.DeviceName,
            ["system_default_volume"] = _system.GetDefault(),
            ["level"] = Math.Round(Math.Clamp(_audio.ReadAudioLevel(), 0, 1) * 100),
            ["buffer"] = Math.Round(Math.Clamp(_audio.ReadBufferLevel(), 0, 1) * 100),
            ["autostart"] = _autostart, ["last_station"] = _lastStationId
        };
    }

    private void StartApi()
    {
        if (_http is not null) return;
        try
        {
            int port = 48960;
            try
            {
                using var d = JsonDocument.Parse(File.ReadAllText(_configPath));
                if (d.RootElement.TryGetProperty("port", out var p) && p.TryGetInt32(out var configured) && configured > 0 && configured < 65536)
                    port = configured;
            }
            catch { }
            _http = new System.Net.HttpListener();
            _http.Prefixes.Add($"http://127.0.0.1:{port}/");
            _http.Start();
            _ = Task.Run(ApiLoopAsync);
        }
        catch (Exception ex)
        {
            _http = null;
            Program.Log("radio: API не поднялся — " + ex.Message);
        }
    }

    private async Task ApiLoopAsync()
    {
        while (_http is { IsListening: true })
        {
            System.Net.HttpListenerContext ctx;
            try { ctx = await _http.GetContextAsync(); }
            catch { break; }
            try
            {
                string path = ctx.Request.Url?.AbsolutePath ?? "/";
                string body = "{\"ok\":false}";
                int code = 404;
                if (path == "/api/state")
                {
                    body = Dispatcher.UIThread.InvokeAsync(BuildState).GetAwaiter().GetResult().ToJsonString();
                    code = 200;
                }
                else if (path == "/api/version")
                {
                    body = new JsonObject { ["program"] = "SiaRadioPlayer", ["version"] = _host.Version, ["stations"] = _stations.Count }.ToJsonString();
                    code = 200;
                }
                else if (path == "/api/window" && ctx.Request.HttpMethod == "POST")
                {
                    // Только локальный показ уже работающего окна из трея.
                    // Без токена: на чистой установке api.token в поставку не входит.
                    (code, body) = await Dispatcher.UIThread.InvokeAsync(ShowFromTrayReply);
                }
                else if (path == "/api/shot")
                {
                    string outPath = ctx.Request.QueryString["out"] ?? "";
                    body = Dispatcher.UIThread.InvokeAsync(() => Shot(outPath)).GetAwaiter().GetResult().ToJsonString();
                    code = 200;
                }
                else if (path == "/api/control")
                {
                    if (!IsAuthorized(ctx))
                    {
                        code = 403;
                        body = "{\"ok\":false,\"error\":\"forbidden\"}";
                    }
                    else
                    {
                        (code, body) = await RunControl(ctx.Request.QueryString["action"] ?? "", ctx.Request.QueryString);
                    }
                }
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.StatusCode = code;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
            catch { try { ctx.Response.Close(); } catch { } }
        }
    }

    /// Выполняется в UI-потоке: IsVisible и opened_count читаются вместе с показом окна.
    private (int code, string body) ShowFromTrayReply()
    {
        (Application.Current as App)?.ShowWindow();
        return (200, new JsonObject { ["ok"] = true, ["visible"] = IsVisible, ["opened_count"] = _openedCount }.ToJsonString());
    }

    private static bool IsAuthorized(System.Net.HttpListenerContext ctx)
    {
        try
        {
            string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "api.token")).Trim();
            string supplied = ctx.Request.Headers["X-Sia-Token"]?.Trim() ?? "";
            return ctx.Request.HttpMethod == "POST" && expected.Length > 0 && string.Equals(expected, supplied, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private async Task<(int code, string body)> RunControl(string action, System.Collections.Specialized.NameValueCollection q)
    {
        string id = q["id"] ?? "";
        switch (action)
        {
            case "select":
            {
                bool found = false;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var station = _stations.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (station is null) return;
                    found = true;
                    SelectStation(station);
                });
                return found ? (200, "{\"ok\":true}") : (404, "{\"ok\":false,\"error\":\"station not found\"}");
            }
            case "primary":
                _ = Dispatcher.UIThread.InvokeAsync(() => _ = OnPrimaryClick());
                return (202, "{\"ok\":true}");
            case "stop":
                await Dispatcher.UIThread.InvokeAsync(() => _audio.Stop());
                return (200, "{\"ok\":true}");
            case "hide-to-tray":
                return await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Close();
                    return (200, new JsonObject { ["ok"] = true, ["visible"] = IsVisible }.ToJsonString());
                });
            case "show-from-tray":
                return await Dispatcher.UIThread.InvokeAsync(ShowFromTrayReply);
            case "favorite":
            {
                bool found = false, favorite = false;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var station = _stations.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (station is null) return;
                    found = true;
                    ToggleFavorite(station);
                    favorite = station.IsFavorite;
                });
                return found ? (200, new JsonObject { ["ok"] = true, ["favorite"] = favorite }.ToJsonString()) : (404, "{\"ok\":false,\"error\":\"station not found\"}");
            }
            case "volume":
            {
                if (!int.TryParse(q["value"], out int volume)) return (400, "{\"ok\":false,\"error\":\"value 0..100 required\"}");
                await Dispatcher.UIThread.InvokeAsync(() => ApplyPlayerVolume(Math.Clamp(volume, 0, 100)));
                return (200, new JsonObject { ["ok"] = true, ["volume"] = _playerValue }.ToJsonString());
            }
            case "system-volume":
            {
                if (!int.TryParse(q["value"], out int volume)) return (400, "{\"ok\":false,\"error\":\"value 0..100 required\"}");
                await Dispatcher.UIThread.InvokeAsync(() => ApplySystemVolume(volume));
                return (200, new JsonObject { ["ok"] = true, ["system_volume"] = _systemVolume.Value }.ToJsonString());
            }
            case "theme":
            {
                string theme = (q["id"] ?? "").Trim().ToLowerInvariant();
                if (!Runtime.Descriptor.Themes.Ordered.Contains(theme, StringComparer.OrdinalIgnoreCase))
                    return (400, "{\"ok\":false,\"error\":\"unknown theme\"}");
                await Dispatcher.UIThread.InvokeAsync(() => Runtime.SetTheme(theme));
                return (200, new JsonObject { ["ok"] = true, ["theme"] = Runtime.State.ThemeId }.ToJsonString());
            }
            case "language":
            {
                string language = (q["id"] ?? "").Trim().ToLowerInvariant();
                if (!Runtime.Descriptor.Languages.Ordered.Contains(language, StringComparer.OrdinalIgnoreCase))
                    return (400, "{\"ok\":false,\"error\":\"unknown language\"}");
                await Dispatcher.UIThread.InvokeAsync(() => Runtime.SetLanguage(language));
                return (200, new JsonObject { ["ok"] = true, ["language"] = Runtime.State.Language }.ToJsonString());
            }
            default:
                return (400, "{\"ok\":false,\"error\":\"unknown action\"}");
        }
    }

    private JsonObject Shot(string path)
    {
        try
        {
            int w = Math.Max(1, (int)Math.Ceiling(Bounds.Width));
            int h = Math.Max(1, (int)Math.Ceiling(Bounds.Height));
            using var bitmap = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
            bitmap.Render(this);
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            bitmap.Save(full);
            return new JsonObject { ["ok"] = true, ["path"] = full, ["width"] = w, ["height"] = h };
        }
        catch (Exception ex) { return new JsonObject { ["ok"] = false, ["error"] = ex.Message }; }
    }

    public void StopWork()
    {
        _meters?.Stop();
        _deviceWatch?.Stop();
        try { _http?.Stop(); } catch { }
        _http = null;
        _deviceHttp.Dispose();
        _audio.Dispose();
        foreach (var bitmap in _covers.Values) bitmap?.Dispose();
        _covers.Clear();
    }
}
