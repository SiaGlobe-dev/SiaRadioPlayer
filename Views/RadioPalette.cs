/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using Avalonia.Media;
using SiaGlobe.UI.Kit.Theming;

namespace SiaRadioPlayer.Views;

/// <summary>
/// Палитра старого домашнего экрана радио. LUMA-1 сохраняет классические зелёно-синие цвета,
/// остальные профили построены из живых цветов и геометрии соответствующей темы SiaGlobe.UI.Kit.
/// </summary>
public sealed class RadioPalette
{
    private static IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));

    /// <summary>Затемняет цвет-заливку кнопки, сохраняя её оттенок.</summary>
    private static IBrush Darken(string hex, double amount)
    {
        Color c = Color.Parse(hex);
        double k = 1.0 - amount;
        return new SolidColorBrush(Color.FromRgb(
            (byte)System.Math.Round(c.R * k),
            (byte)System.Math.Round(c.G * k),
            (byte)System.Math.Round(c.B * k)));
    }

    public IBrush PageBg { get; private init; } = B("#F2F5FA");
    public IBrush PanelBg { get; private init; } = B("#FFFFFF");
    public IBrush Text { get; private init; } = B("#0F2340");
    public IBrush Muted { get; private init; } = B("#51637B");
    public IBrush Border { get; private init; } = B("#DCE6F2");
    public IBrush SelectedBg { get; private init; } = B("#D6E9F8");
    public IBrush SelectedBorder { get; private init; } = B("#2196F3");
    public IBrush ControlBlue { get; private init; } = B("#0078D7");
    public IBrush SliderTrack { get; private init; } = B("#D1CCCE");
    public IBrush SliderThumb { get; private init; } = B("#0078D7");
    public IBrush StarOn { get; private init; } = B("#F4B400");
    public IBrush StarOff { get; private init; } = B("#A8AFB7");
    public IBrush MusicBg { get; private init; } = B("#4CAF50");
    public IBrush MusicFg { get; private init; } = B("#FFFFFF");
    public IBrush AirBg { get; private init; } = B("#2196F3");
    public IBrush AirFg { get; private init; } = B("#FFFFFF");
    public IBrush PlayBg { get; private init; } = B("#4CAF50");
    public IBrush PlayHoverBg { get; private init; } = Darken("#4CAF50", 0.10);
    public IBrush PlayPressedBg { get; private init; } = Darken("#4CAF50", 0.17);
    public IBrush PlayFg { get; private init; } = B("#FFFFFF");
    public IBrush StopBg { get; private init; } = B("#E23B3B");
    public IBrush StopHoverBg { get; private init; } = Darken("#E23B3B", 0.10);
    public IBrush StopPressedBg { get; private init; } = Darken("#E23B3B", 0.17);
    public IBrush StopFg { get; private init; } = B("#FFFFFF");
    public IBrush LevelBg { get; private init; } = B("#8CC2ED");
    public IBrush LevelFill { get; private init; } = B("#0078D7");
    public IBrush LevelText { get; private init; } = B("#0078D7");
    public IBrush ProgressTrack { get; private init; } = B("#D8DDE5");
    public IBrush ProgressFill { get; private init; } = B("#4CAF50");
    public IBrush CheckGlyph { get; private init; } = B("#FFFFFF");
    public IBrush CheckOffBorder { get; private init; } = B("#8EA2B8");
    public IBrush CoverBg { get; private init; } = B("#EAF3FD");
    public IBrush CoverText { get; private init; } = B("#2196F3");

    public double RowRadius { get; private init; } = 12;
    public double HeaderRadius { get; private init; } = 8;
    public double ButtonRadius { get; private init; } = 8;
    public double SliderRadius { get; private init; } = 9;
    public double TrackRadius { get; private init; } = 10;
    public double ThumbRadius { get; private init; } = 7;
    public double CheckRadius { get; private init; } = 4;
    public double RowBorder { get; private init; } = 1;
    public double SelectedBorderThickness { get; private init; } = 1.6;
    public double SliderBorder { get; private init; }

    public static RadioPalette For(string? themeId)
    {
        string id = (themeId ?? "luma-1").Trim().ToLowerInvariant();
        if (id == "luma-1") return new RadioPalette();
        SiaThemeSpec t = SiaThemeRuntime.Resolve(id);
        bool dark = id is "vectra-9" or "qubit-11";
        bool vectra = id == "vectra-9";
        IBrush fgOnBright = dark ? B(t.Bg) : B("#FFFFFF");
        return new RadioPalette
        {
            PageBg = B(t.Bg), PanelBg = B(t.Panel), Text = B(t.Text), Muted = B(t.Muted),
            Border = B(t.LineStrong), SelectedBg = B(t.AccentSoft), SelectedBorder = B(t.Accent),
            ControlBlue = B(t.Accent), SliderTrack = B(t.SliderTrack), SliderThumb = B(t.Accent),
            StarOn = B(t.Warn), StarOff = B(t.Muted),
            MusicBg = B(t.Green), MusicFg = fgOnBright,
            AirBg = B(t.Blue), AirFg = fgOnBright,
            PlayBg = B(t.Green), PlayHoverBg = Darken(t.Green, 0.10), PlayPressedBg = Darken(t.Green, 0.17), PlayFg = fgOnBright,
            StopBg = B(t.Alarm), StopHoverBg = Darken(t.Alarm, 0.10), StopPressedBg = Darken(t.Alarm, 0.17), StopFg = fgOnBright,
            LevelBg = B(t.LineStrong), LevelFill = B(t.Accent), LevelText = B(t.Accent),
            ProgressTrack = B(t.LineStrong), ProgressFill = B(t.Green),
            CheckGlyph = fgOnBright, CheckOffBorder = B(t.Muted),
            CoverBg = B(t.PanelAlt), CoverText = B(t.Blue),
            RowRadius = t.CardRadius, HeaderRadius = t.ButtonRadius, ButtonRadius = t.ButtonRadius,
            SliderRadius = System.Math.Min(12, t.CardRadius), TrackRadius = vectra ? 0 : System.Math.Min(10, t.ButtonRadius),
            ThumbRadius = vectra ? 0 : System.Math.Min(8, t.ButtonRadius), CheckRadius = vectra ? 0 : System.Math.Min(6, t.ButtonRadius),
            RowBorder = t.CardBorderThickness, SelectedBorderThickness = System.Math.Max(2, t.CardBorderThickness),
            SliderBorder = t.CardBorderThickness
        };
    }
}
