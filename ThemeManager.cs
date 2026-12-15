using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace CliampMini;

public sealed class ThemeConfig
{
    public string BgHard { get; set; } = "#1d2021";
    public string Bg { get; set; } = "#282828";
    public string Bg1 { get; set; } = "#3c3836";
    public string Bg2 { get; set; } = "#504945";
    public string BorderOuter { get; set; } = "#665c54";
    public string RecessBg { get; set; } = "#141617";
    public string Fg { get; set; } = "#ebdbb2";
    public string FgDim { get; set; } = "#a89984";
    public string FgMuted { get; set; } = "#7c6f64";
    public string Green { get; set; } = "#b8bb26";
    public string Yellow { get; set; } = "#fabd2f";
    public string Orange { get; set; } = "#fe8019";
    public string Red { get; set; } = "#fb4934";
    public string SpectrumBottom { get; set; } = "#427b58";
}

internal sealed class AppSettings
{
    public string Theme { get; set; } = "gruvbox";
}

public static class ThemeManager
{
    private static readonly string ThemesDir = Path.Combine(AppContext.BaseDirectory, "themes");
    private static readonly string SettingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ThemeConfig Current { get; private set; } = new();
    public static string CurrentThemeName { get; private set; } = "gruvbox";

    public static void EnsureDefaultThemes()
    {
        Directory.CreateDirectory(ThemesDir);

        var presets = new Dictionary<string, ThemeConfig>
        {
            ["gruvbox"] = new ThemeConfig(),
            ["dracula"] = new ThemeConfig
            {
                BgHard = "#1e1f29",
                Bg = "#282a36",
                Bg1 = "#343746",
                Bg2 = "#44475a",
                BorderOuter = "#6272a4",
                RecessBg = "#191a21",
                Fg = "#f8f8f2",
                FgDim = "#bfbfbf",
                FgMuted = "#6272a4",
                Green = "#50fa7b",
                Yellow = "#f1fa8c",
                Orange = "#ffb86c",
                Red = "#ff5555",
                SpectrumBottom = "#bd93f9"
            },
            ["catppuccin"] = new ThemeConfig
            {
                BgHard = "#11111b",
                Bg = "#1e1e2e",
                Bg1 = "#313244",
                Bg2 = "#45475a",
                BorderOuter = "#b4befe",
                RecessBg = "#181825",
                Fg = "#cdd6f4",
                FgDim = "#a6adc8",
                FgMuted = "#6c7086",
                Green = "#a6e3a1",
                Yellow = "#f9e2af",
                Orange = "#fab387",
                Red = "#f38ba8",
                SpectrumBottom = "#89b4fa"
            },
            ["winamp"] = new ThemeConfig
            {
                BgHard = "#11131a",
                Bg = "#1e212b",
                Bg1 = "#2c3140",
                Bg2 = "#3e4559",
                BorderOuter = "#525b75",
                RecessBg = "#0a0c10",
                Fg = "#e2e8f0",
                FgDim = "#94a3b8",
                FgMuted = "#475569",
                Green = "#00ff66",
                Yellow = "#ffd60a",
                Orange = "#ff9f1c",
                Red = "#ff3b30",
                SpectrumBottom = "#008f39"
            }
        };

        foreach (var (name, cfg) in presets)
        {
            var path = Path.Combine(ThemesDir, $"{name}.json");
            if (!File.Exists(path))
            {
                File.WriteAllText(path, JsonSerializer.Serialize(cfg, JsonOpts));
            }
        }
    }

    public static List<string> GetAvailableThemes()
    {
        EnsureDefaultThemes();
        return Directory.GetFiles(ThemesDir, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string LoadSavedThemeName()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (!string.IsNullOrWhiteSpace(settings?.Theme))
                    return settings.Theme;
            }
        }
        catch { }

        return "gruvbox";
    }

    public static void SaveThemeName(string themeName)
    {
        try
        {
            var json = JsonSerializer.Serialize(new AppSettings { Theme = themeName }, JsonOpts);
            File.WriteAllText(SettingsPath, json);
        }
        catch { }
    }

    public static ThemeConfig LoadAndApply(ResourceDictionary resources, string? themeName = null)
    {
        EnsureDefaultThemes();

        string targetName = string.IsNullOrWhiteSpace(themeName)
            ? LoadSavedThemeName()
            : themeName;

        string themePath = Path.Combine(ThemesDir, $"{targetName}.json");
        if (!File.Exists(themePath))
        {
            targetName = "gruvbox";
            themePath = Path.Combine(ThemesDir, "gruvbox.json");
        }

        ThemeConfig config;
        try
        {
            var json = File.ReadAllText(themePath);
            config = JsonSerializer.Deserialize<ThemeConfig>(json, JsonOpts) ?? new ThemeConfig();
        }
        catch
        {
            config = new ThemeConfig();
        }

        Current = config;
        CurrentThemeName = targetName;
        SaveThemeName(targetName);

        SetBrush(resources, "GvBgHard", config.BgHard, "#1d2021");
        SetBrush(resources, "GvBg", config.Bg, "#282828");
        SetBrush(resources, "GvBg1", config.Bg1, "#3c3836");
        SetBrush(resources, "GvBg2", config.Bg2, "#504945");
        SetBrush(resources, "GvBorderOuter", config.BorderOuter, "#665c54");
        SetBrush(resources, "GvRecessBg", config.RecessBg, "#141617");
        SetBrush(resources, "GvFg", config.Fg, "#ebdbb2");
        SetBrush(resources, "GvFgDim", config.FgDim, "#a89984");
        SetBrush(resources, "GvFgMuted", config.FgMuted, "#7c6f64");
        SetBrush(resources, "GvGreen", config.Green, "#b8bb26");
        SetBrush(resources, "GvYellow", config.Yellow, "#fabd2f");
        SetBrush(resources, "GvOrange", config.Orange, "#fe8019");
        SetBrush(resources, "GvRed", config.Red, "#fb4934");

        return config;
    }

    public static Color ParseColor(string hex, string fallbackHex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return (Color)ColorConverter.ConvertFromString(fallbackHex);
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex, string fallbackHex)
    {
        var color = ParseColor(hex, fallbackHex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    public static ThemeConfig PeekTheme(string themeName)
    {
        try
        {
            string path = Path.Combine(ThemesDir, $"{themeName}.json");
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<ThemeConfig>(File.ReadAllText(path), JsonOpts) ?? new ThemeConfig();
            }
        }
        catch { }

        return new ThemeConfig();
    }
}