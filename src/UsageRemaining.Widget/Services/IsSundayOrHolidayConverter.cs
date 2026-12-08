using System.Globalization;
using System.Windows.Data;

namespace UsageRemaining.Widget.Services;

public sealed class IsSundayOrHolidayConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values[0] is DateTime day && (day.DayOfWeek == DayOfWeek.Sunday ||
            values[1] is IReadOnlySet<DateOnly> holidays && holidays.Contains(DateOnly.FromDateTime(day)));

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
