/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SiaRadioPlayer.Views;

/// <summary>Вертикальный регулятор прежнего экрана радио; цвета и скругления следуют выбранной теме.</summary>
public sealed class LegacyVolumeSlider : Border
{
    public event Action<int>? ValueChanged;

    private readonly Grid _area = new() { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
    private readonly Border _track = new();
    private readonly Border _thumb = new();
    private readonly TextBlock _number = new();
    private readonly TextBlock _caption = new();
    private readonly TextBlock _icon = new();
    private readonly bool _primary;
    private int _value;
    private bool _dragging;

    public int Value => _value;
    public bool IsDragging => _dragging;

    public LegacyVolumeSlider(string label, bool primary, int initialValue)
    {
        _primary = primary;
        Width = 76;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto") };

        _track.Width = 20;
        _track.HorizontalAlignment = HorizontalAlignment.Center;
        _track.VerticalAlignment = VerticalAlignment.Stretch;
        _track.Margin = new Thickness(0, 16, 0, 16);
        _thumb.Width = 30;
        _thumb.Height = 30;
        _thumb.HorizontalAlignment = HorizontalAlignment.Center;
        _thumb.VerticalAlignment = VerticalAlignment.Top;
        _area.Children.Add(_track);
        _area.Children.Add(_thumb);
        Grid.SetRow(_area, 0);

        _number.FontSize = 18;
        _number.FontWeight = FontWeight.Bold;
        _number.HorizontalAlignment = HorizontalAlignment.Center;
        _number.TextAlignment = TextAlignment.Center;
        _number.Margin = new Thickness(0, 4, 0, 2);
        Grid.SetRow(_number, 1);

        _icon.Text = primary ? "🔊" : "⚙";
        _icon.FontFamily = new FontFamily("Segoe UI Symbol");
        _icon.FontSize = 20;
        _icon.HorizontalAlignment = HorizontalAlignment.Center;
        _icon.TextAlignment = TextAlignment.Center;
        _icon.Margin = new Thickness(0, 0, 0, 2);
        Grid.SetRow(_icon, 2);

        _caption.Text = label;
        _caption.FontSize = 14;
        _caption.HorizontalAlignment = HorizontalAlignment.Center;
        _caption.TextAlignment = TextAlignment.Center;
        _caption.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetRow(_caption, 3);

        layout.Children.Add(_area);
        layout.Children.Add(_number);
        layout.Children.Add(_icon);
        layout.Children.Add(_caption);
        Child = layout;

        _area.SizeChanged += (_, _) => PositionThumb();
        _area.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_area).Properties.IsLeftButtonPressed) return;
            _dragging = true;
            e.Pointer.Capture(_area);
            ApplyY(e.GetPosition(_area).Y);
            e.Handled = true;
        };
        _area.PointerMoved += (_, e) =>
        {
            if (!_dragging) return;
            if (!e.GetCurrentPoint(_area).Properties.IsLeftButtonPressed) { _dragging = false; return; }
            ApplyY(e.GetPosition(_area).Y);
            e.Handled = true;
        };
        _area.PointerReleased += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        _area.PointerCaptureLost += (_, _) => _dragging = false;
        SetValueSilent(initialValue);
        ApplyTheme(RadioPalette.For("luma-1"));
    }

    public void ApplyTheme(RadioPalette p)
    {
        Background = p.PanelBg;
        CornerRadius = new CornerRadius(p.SliderRadius);
        BorderBrush = p.Border;
        BorderThickness = new Thickness(p.SliderBorder);
        _track.Background = p.SliderTrack;
        _track.CornerRadius = new CornerRadius(p.TrackRadius);
        _thumb.Background = p.SliderThumb;
        _thumb.CornerRadius = new CornerRadius(p.ThumbRadius);
        _number.Foreground = _primary ? p.ControlBlue : p.Muted;
        _icon.Foreground = _primary ? p.Text : p.Muted;
        _caption.Foreground = p.Muted;
    }

    public void SetValueSilent(int value)
    {
        _value = Math.Clamp(value, 0, 100);
        _number.Text = _value.ToString();
        PositionThumb();
    }

    public void SetLabel(string text) => _caption.Text = text;

    private void PositionThumb()
    {
        double travel = Math.Max(0, _area.Bounds.Height - 46);
        _thumb.Margin = new Thickness(0, 16 + (100 - _value) / 100.0 * travel, 0, 0);
    }

    private void ApplyY(double y)
    {
        double travel = _area.Bounds.Height - 46;
        if (travel <= 0) return;
        double progress = 1.0 - Math.Clamp((y - 31) / travel, 0.0, 1.0);
        int next = (int)Math.Round(progress * 100);
        if (next == _value) return;
        _value = Math.Clamp(next, 0, 100);
        _number.Text = _value.ToString();
        PositionThumb();
        ValueChanged?.Invoke(_value);
    }
}
