using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ClipSidePanel.Models;

namespace ClipSidePanel.UI.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        bool invert = parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase);
        if (invert)
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is Visibility v && v == Visibility.Visible;
    }
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool hasText = value is string s && !string.IsNullOrEmpty(s);
        bool invert = parameter is string p && p.Equals("Invert", StringComparison.OrdinalIgnoreCase);
        if (invert)
        {
            hasText = !hasText;
        }

        return hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

public sealed class ClipTypeToBadgeBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush TextBadgeBg = CreateFrozenBrush(0x32, 0x32, 0x3A);
    private static readonly SolidColorBrush LinkBadgeBg = CreateFrozenBrush(0x1E, 0x2B, 0x45);
    private static readonly SolidColorBrush ImageBadgeBg = CreateFrozenBrush(0x14, 0x33, 0x2A);
    private static readonly SolidColorBrush SecretBadgeBg = CreateFrozenBrush(0x36, 0x1D, 0x26);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is ClipContentType type
            ? type switch
            {
                ClipContentType.Link => LinkBadgeBg,
                ClipContentType.Image => ImageBadgeBg,
                ClipContentType.Secret => SecretBadgeBg,
                _ => TextBadgeBg
            }
            : TextBadgeBg;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class ClipTypeToBadgeForegroundConverter : IValueConverter
{
    private static readonly SolidColorBrush TextBadgeFg = CreateFrozenBrush(0xD4, 0xD4, 0xD8);
    private static readonly SolidColorBrush LinkBadgeFg = CreateFrozenBrush(0x60, 0xA5, 0xFA);
    private static readonly SolidColorBrush ImageBadgeFg = CreateFrozenBrush(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush SecretBadgeFg = CreateFrozenBrush(0xFB, 0x71, 0x85);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is ClipContentType type
            ? type switch
            {
                ClipContentType.Link => LinkBadgeFg,
                ClipContentType.Image => ImageBadgeFg,
                ClipContentType.Secret => SecretBadgeFg,
                _ => TextBadgeFg
            }
            : TextBadgeFg;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class ClipTypeToTextBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush NormalTextFg = CreateFrozenBrush(0xF4, 0xF4, 0xF5);
    private static readonly SolidColorBrush LinkTextFg = CreateFrozenBrush(0x93, 0xC5, 0xFD);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is ClipContentType type && type == ClipContentType.Link
            ? LinkTextFg
            : NormalTextFg;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class PinnedToBorderBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush DefaultBorder = CreateFrozenBrush(0x3F, 0x3F, 0x46);
    private static readonly SolidColorBrush PinnedBorder = CreateFrozenBrush(0x63, 0x66, 0xF1);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is bool isPinned && isPinned ? PinnedBorder : DefaultBorder;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
