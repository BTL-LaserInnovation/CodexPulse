using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using UsageRemaining.Widget.Services;
using Calendar = System.Windows.Controls.Calendar;

namespace UsageRemaining.Widget;

public partial class GoogleEventDialog
{
    private void DatePicker_Opened(object? sender, RoutedEventArgs e)
    {
        if (sender is not DatePicker picker || picker.Template.FindName("PART_Popup", picker) is not Popup { Child: Calendar calendar } popup ||
            !connectedDateCalendars.Add(calendar)) return;
        BackgroundOpacity.SetValue(calendar, 1);
        calendar.PreviewMouseLeftButtonUp += (_, args) =>
        {
            if (DayButtonFrom(args.OriginalSource) is { IsEnabled: true, IsBlackedOut: false, DataContext: DateTime day } &&
                calendar.SelectedDate == day)
                CommitPopupDate(picker, day);
        };
        calendar.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Space && calendar.DisplayMode == CalendarMode.Month &&
                DayButtonFrom(args.OriginalSource) is { IsEnabled: true, IsBlackedOut: false, DataContext: DateTime day })
                CommitPopupDate(picker, day);
        };
        calendar.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, args) =>
        {
            // WPF may already have recycled the spillover button for the new month by this point.
            if (picker.IsDropDownOpen && args.OriginalSource is CalendarDayButton { IsEnabled: true, IsBlackedOut: false } &&
                calendar.SelectedDate is { } day)
                CommitPopupDate(picker, day);
        }), true);
        if (loadHolidays is not null) ConnectHolidayLookup(calendar, popup, loadHolidays);
    }

    private static CalendarDayButton? DayButtonFrom(object source)
    {
        for (var item = source as Visual; item is not null; item = VisualTreeHelper.GetParent(item) as Visual)
            if (item is CalendarDayButton day) return day;
        return null;
    }

    private void CommitPopupDate(DatePicker picker, DateTime day)
    {
        SetPopupDate(picker, day);
        var other = picker == StartDateInput ? EndDateInput : StartDateInput;
        if (!TryReadDate(other, out var otherDate)) return;
        var chosen = DateOnly.FromDateTime(day);
        if (picker == StartDateInput ? chosen > otherDate : chosen < otherDate) SetPopupDate(other, day);
    }

    private void SetPopupDate(DatePicker picker, DateTime day)
    {
        // Choosing the already-selected day also repairs invalid text preserved by the date editor.
        invalidDateTexts.Remove(picker);
        restoringDateTexts.Remove(picker);
        picker.SelectedDate = day;
        picker.Text = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private void ConnectHolidayLookup(Calendar calendar, Popup popup,
        Func<DateOnly, DateOnly, CancellationToken, Task<IReadOnlySet<DateOnly>>> lookup)
    {
        CancellationTokenSource? active = null;
        (DateOnly First, DateOnly Last)? displayed = null;
        async Task RefreshAsync()
        {
            (DateOnly First, DateOnly Last)? visible = popup.IsOpen && calendar.DisplayMode == CalendarMode.Month && !lifetime.IsCancellationRequested
                ? VisiblePickerDays(calendar) : null;
            if (visible == displayed) return;
            displayed = visible;
            active?.Cancel();
            calendar.Tag = null;
            if (visible is not { } range) return;

            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            active = request;
            try
            {
                var dates = await lookup(range.First, range.Last, request.Token);
                if (!request.IsCancellationRequested) calendar.Tag = dates;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                if (!request.IsCancellationRequested)
                {
                    displayed = null;
                    Trace.TraceWarning("Calendar holiday lookup failed: {0}", exception.GetType().Name);
                }
            }
            finally { if (active == request) active = null; }
        }

        popup.Opened += (_, _) => _ = RefreshAsync();
        popup.Closed += (_, _) => _ = RefreshAsync();
        calendar.DisplayDateChanged += (_, _) => _ = RefreshAsync();
        calendar.DisplayModeChanged += (_, _) => _ = RefreshAsync();
        _ = RefreshAsync();
    }

    private static (DateOnly First, DateOnly Last) VisiblePickerDays(Calendar calendar)
    {
        var month = new DateOnly(calendar.DisplayDate.Year, calendar.DisplayDate.Month, 1);
        var leading = (month.DayOfWeek - calendar.FirstDayOfWeek + 7) % 7;
        // WPF includes the entire preceding week when the month starts on the first weekday.
        var first = month.DayNumber - (leading == 0 ? 7 : leading);
        return (DateOnly.FromDayNumber(Math.Max(0, first)),
            DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, first + 41)));
    }
}
