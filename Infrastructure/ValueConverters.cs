using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace YandexBooksDesktop.Infrastructure;

/// <summary>
/// Converts a 0..100 percentage into a proportional star <see cref="GridLength"/>.
/// Used to draw the two-tone reading-progress bar with grid columns that always
/// sum to 100, so each column width equals its percentage.
/// </summary>
public sealed class PercentToStarConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var percent = value switch
        {
            double d => d,
            int i => i,
            _ => 0d
        };

        if (percent < 0 || double.IsNaN(percent))
        {
            percent = 0;
        }

        return new GridLength(percent, GridUnitType.Star);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>
/// Converts a bool to <see cref="Visibility"/>. Pass "invert" as the parameter to
/// collapse when the value is true instead of false.
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var flag = value is bool b && b;
        if (parameter is string s && string.Equals(s, "invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
