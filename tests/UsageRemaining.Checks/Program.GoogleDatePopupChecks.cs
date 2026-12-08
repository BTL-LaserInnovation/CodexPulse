using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UsageRemaining.Widget;
using UsageRemaining.Widget.Models;

namespace UsageRemaining.Checks;

internal static partial class Program
{
    private static Task DatePopupIdle(DispatcherObject control) =>
        control.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private static async Task<Calendar> OpenDatePopup(DatePicker picker)
    {
        ((Button)picker.Template.FindName("PART_Button", picker)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await DatePopupIdle(picker);
        var popup = (Popup)picker.Template.FindName("PART_Popup", picker);
        if (!popup.IsOpen || popup.Child is not Calendar calendar) throw new InvalidOperationException("Missing open calendar popup");
        return calendar;
    }

    private static CalendarDayButton PopupDay(Calendar calendar, DateTime date) =>
        Descendants<CalendarDayButton>(calendar).Single(button => button.IsVisible && Equals(button.DataContext, date));

    private static async Task ClickDate(Calendar calendar, DateTime date)
    {
        var button = PopupDay(calendar, date);
        var point = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), calendar);
        var route = new List<string>();
        // The popup owns a separate HWND and captures its subtree. Route input on its hit-tested visual.
        foreach (var (preview, bubble) in new[] { (Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent), (Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent) })
        {
            var target = calendar.InputHitTest(point) as FrameworkElement ?? throw new InvalidOperationException("Missing popup day hit target");
            route.Add($"{preview.Name}={target.DataContext:yyyy-MM-dd} via {target.GetType().Name}");
            var input = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = preview };
            target.RaiseEvent(input);
            if (!input.Handled) { input.RoutedEvent = bubble; target.RaiseEvent(input); }
        }
        await DatePopupIdle(calendar);
        if (calendar.IsVisible || calendar.SelectedDate != date)
            Console.WriteLine($"Calendar mouse target {date:yyyy-MM-dd}, selected {calendar.SelectedDate:yyyy-MM-dd}, visible={calendar.IsVisible}, {string.Join(", ", route)}");
    }

    private static async Task DatePopupKey(Calendar calendar, Key key)
    {
        var target = Keyboard.FocusedElement as UIElement ?? calendar;
        var source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("Missing calendar keyboard focus");
        foreach (var (preview, bubble) in new[] { (Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent), (Keyboard.PreviewKeyUpEvent, Keyboard.KeyUpEvent) })
        {
            var input = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = preview };
            target.RaiseEvent(input);
            if (!input.Handled) { input.RoutedEvent = bubble; target.RaiseEvent(input); }
        }
        await DatePopupIdle(calendar);
    }

    private static async Task GoogleDatePopupInteractionChecks(MainWindow owner, IReadOnlyList<GoogleCalendarInfo> calendars)
    {
        await GoogleDatePopupHolidayChecks(owner, calendars);
        var initial = new DateTime(2027, 1, 6);
        var december = new DateTime(2026, 12, 28);
        var january = new DateTime(2027, 1, 2);
        GoogleEventDialogRequest? captured = null;
        var dialog = new GoogleEventDialog(calendars, null, DateOnly.FromDateTime(initial), (request, _) =>
        {
            captured = request;
            throw new InvalidOperationException("Fixture keeps editor open");
        }) { Owner = owner };
        dialog.Show();
        try
        {
            await DatePopupIdle(dialog);
            var start = (DatePicker)dialog.FindName("StartDateInput");
            var end = (DatePicker)dialog.FindName("EndDateInput");
            var save = (Button)dialog.FindName("SaveButton");
            ((TextBox)dialog.FindName("TitleInput")).Text = "Popup date fixture";
            await ClickDate(await OpenDatePopup(end), december);
            Check(!end.IsDropDownOpen && end.SelectedDate == december && start.SelectedDate == december,
                $"mouse choice of spillover end {december:yyyy-MM-dd} pulls the start back (open={end.IsDropDownOpen}, start={start.Text}, end={end.Text})");
            await ClickDate(await OpenDatePopup(start), january);
            Check(!start.IsDropDownOpen && start.SelectedDate == january && end.SelectedDate == january,
                $"mouse choice of spillover start {january:yyyy-MM-dd} pushes the end forward (open={start.IsDropDownOpen}, start={start.Text}, end={end.Text})");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(captured?.Event.StartDate == DateOnly.FromDateTime(january) && captured.Event.EndDate == DateOnly.FromDateTime(january.AddDays(1)),
                "corrected one-day all-day selection still saves an exclusive end date");
            var calendar = await OpenDatePopup(start);
            PopupDay(calendar, january).Focus();
            await DatePopupKey(calendar, Key.Right);
            Check(start.IsDropDownOpen && end.SelectedDate == january, "arrow-key browsing past the end does not correct its date");
            await DatePopupKey(calendar, Key.Escape);
            Check(!start.IsDropDownOpen && start.SelectedDate == january && end.SelectedDate == january,
                "Escape cancels the pending date choice without changing the range");
            calendar = await OpenDatePopup(start);
            PopupDay(calendar, january).Focus();
            await DatePopupKey(calendar, Key.Right);
            await DatePopupKey(calendar, Key.Enter);
            var nextDay = january.AddDays(1);
            Check(!start.IsDropDownOpen && start.SelectedDate == nextDay && end.SelectedDate == nextDay,
                $"Enter commits the highlighted start and corrects the end (start={start.Text}, end={end.Text})");
            calendar = await OpenDatePopup(end);
            PopupDay(calendar, nextDay).Focus();
            await DatePopupKey(calendar, Key.Left);
            await DatePopupKey(calendar, Key.Space);
            Check(!end.IsDropDownOpen && start.SelectedDate == january && end.SelectedDate == january,
                $"Space commits the highlighted end and corrects the start (start={start.Text}, end={end.Text})");
            await ClickDate(await OpenDatePopup(end), january.AddDays(5));
            await ClickDate(await OpenDatePopup(start), january.AddDays(1));
            Check(start.SelectedDate == january.AddDays(1) && end.SelectedDate == january.AddDays(5), "valid popup changes retain the opposite date");
            DateEditor(start).Focus();
            DateEditor(start).Text = "2027-01-08";
            save.Focus();
            await DatePopupIdle(dialog);
            captured = null;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(start.SelectedDate == new DateTime(2027, 1, 8) && end.SelectedDate == january.AddDays(5) && captured is null,
                "typing a reversed start leaves the end unchanged for normal save validation");
            DateEditor(end).Focus();
            DateEditor(end).Text = "2027-01-06";
            save.Focus();
            await DatePopupIdle(dialog);
            Check(start.SelectedDate == new DateTime(2027, 1, 8) && end.SelectedDate == initial, "typing a reversed end does not adjust the start");
            ((CheckBox)dialog.FindName("AllDayInput")).IsChecked = false;
            var startTime = (ComboBox)dialog.FindName("StartTimeInput");
            var endTime = (ComboBox)dialog.FindName("EndTimeInput");
            startTime.Text = "18:23";
            endTime.Text = "07:41";
            await ClickDate(await OpenDatePopup(start), new DateTime(2027, 1, 8));
            Check(start.SelectedDate == end.SelectedDate && end.SelectedDate == new DateTime(2027, 1, 8)
                && startTime.Text == "18:23" && endTime.Text == "07:41", "reselecting the same start corrects only the reversed date and preserves both times");
            await ClickDate(await OpenDatePopup(end), new DateTime(2027, 1, 8));
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(captured is null && startTime.Text == "18:23" && endTime.Text == "07:41"
                && ((TextBlock)dialog.FindName("StatusText")).Text.Contains("종료 시각"),
                "choosing an equal date leaves a reversed time pair for existing save validation");
        }
        finally { dialog.Close(); }
    }

    private static async Task GoogleDatePopupHolidayChecks(MainWindow owner, IReadOnlyList<GoogleCalendarInfo> calendars)
    {
        const string holidayCalendar = "ko.south_korea#holiday@group.v.calendar.google.com";
        var january = new DateTime(2027, 1, 6);
        var march = new DateTime(2027, 3, 3);
        var holidays = new HashSet<DateTime> { new(2026, 12, 29), january, new(2027, 2, 2), march, new(2027, 4, 2) };
        GoogleCalendarEvent Event(DateTime date, string category)
        {
            var day = DateOnly.FromDateTime(date);
            return FakeGoogleCalendarService.Event(category + day, category, day, day.AddDays(1)) with { CalendarId = holidayCalendar, Description = category };
        }
        using var google = new FakeGoogleCalendarService();
        google.SetFixtureState(google.State with { SelectedCalendarIds = new HashSet<string> { holidayCalendar },
            Events = holidays.Select(date => Event(date, "공휴일")).Append(Event(january.AddDays(-1), "기념일")).ToArray() });
        var requests = new List<(DateOnly First, DateOnly Last)>();
        var held = new List<TaskCompletionSource<IReadOnlySet<DateOnly>>>();
        var delay = false;
        Task<IReadOnlySet<DateOnly>> Load(DateOnly first, DateOnly last, CancellationToken token)
        {
            requests.Add((first, last));
            if (!delay) return google.GetPublicHolidayDatesAsync(first, last, token);
            var response = new TaskCompletionSource<IReadOnlySet<DateOnly>>(TaskCreationOptions.RunContinuationsAsynchronously);
            held.Add(response);
            return response.Task;
        }
        var dialog = new GoogleEventDialog(calendars, null, DateOnly.FromDateTime(january), (_, _) => Task.CompletedTask, loadHolidays: Load) { Owner = owner };
        dialog.Show();
        try
        {
            await DatePopupIdle(dialog);
            var picker = (DatePicker)dialog.FindName("StartDateInput");
            var endPicker = (DatePicker)dialog.FindName("EndDateInput");
            var calendar = await OpenDatePopup(endPicker);
            var coral = ((SolidColorBrush)dialog.FindResource("CoralBrush")).Color;
            var normal = ((SolidColorBrush)dialog.FindResource("TextBrush")).Color;
            var muted = ((SolidColorBrush)dialog.FindResource("MutedBrush")).Color;
            const double adjacentOpacity = .4;
            var mainMonth = WindowField<DateTime>(owner, "month");
            var mainAdjacent = ((UniformGrid)owner.FindName("DaysPanel")).Children.OfType<Button>()
                .Where(button => button.Tag is DateTime date && (date.Year != mainMonth.Year || date.Month != mainMonth.Month))
                .Select(button => ((Grid)button.Content).Children.OfType<TextBlock>().Single()).ToArray();
            Check(mainAdjacent.All(number => number.Opacity == adjacentOpacity) &&
                new[] { muted, coral }.All(color => mainAdjacent.Any(number => ((SolidColorBrush)number.Foreground).Color == color)),
                "main month view renders muted and coral spillover numerals at exactly 40 percent opacity");
            TextBlock Number(DateTime date) => Descendants<TextBlock>(PopupDay(calendar, date)).Single(text => text.IsVisible);
            Color Ink(DateTime date) => ((SolidColorBrush)Number(date).Foreground).Color;
            Button NextMonth()
            {
                var item = (CalendarItem)calendar.Template.FindName("PART_CalendarItem", calendar);
                return (Button)item.Template.FindName("PART_NextButton", item);
            }
            void CheckNumerals(string pickerName)
            {
                var days = Descendants<CalendarDayButton>(calendar).Where(button => button.IsVisible).ToArray();
                var mismatches = new List<string>();
                foreach (var button in days)
                {
                    var date = (DateTime)button.DataContext;
                    var inDisplayMonth = date.Month == calendar.DisplayDate.Month && date.Year == calendar.DisplayDate.Year;
                    var red = date.DayOfWeek == DayOfWeek.Sunday || holidays.Contains(date);
                    var expected = red ? coral : inDisplayMonth ? normal : muted;
                    var number = Descendants<TextBlock>(button).Single(text => text.IsVisible);
                    var actual = ((SolidColorBrush)number.Foreground).Color;
                    if (actual != expected || number.Opacity != (inDisplayMonth ? 1 : adjacentOpacity))
                        mismatches.Add($"{date:yyyy-MM-dd} rendered {actual} at {number.Opacity}");
                }
                Check(days.Length == 42 && mismatches.Count == 0,
                    $"{pickerName} {calendar.DisplayDate:yyyy-MM} renders all current/adjacent numeral colors at 100/40 percent. {string.Join(", ", mismatches)}");
            }
            CheckNumerals("end popup");
            NextMonth().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DatePopupIdle(dialog);
            CheckNumerals("navigated end popup");
            endPicker.IsDropDownOpen = false;
            await DatePopupIdle(dialog);
            calendar = await OpenDatePopup(picker);
            CheckNumerals("start popup");
            var firstVisible = Descendants<CalendarDayButton>(calendar).Where(button => button.IsVisible)
                .Select(button => DateOnly.FromDateTime((DateTime)button.DataContext)).Order().ToArray();
            Check(requests.Contains((firstVisible.First(), firstVisible.Last())), "holiday lookup includes every rendered date, including adjacent months");
            Check(PopupDay(calendar, january).IsSelected && Ink(january) == coral && Ink(new DateTime(2027, 1, 3)) == coral && Number(january).Opacity == 1,
                "selected public holiday and current-month Sunday render bright coral numerals");
            Check(Ink(new DateTime(2027, 1, 5)) == normal && Ink(new DateTime(2027, 1, 4)) == normal, "weekday observance and regular weekday retain ordinary numeral color");
            CaptureGoogleElement(calendar, "google-datepicker-holiday-spillover-fixture");
            var next = NextMonth();
            delay = true;
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => held.Count == 1, "February holiday lookup starts");
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => held.Count == 2, "March holiday lookup starts while February is pending");
            var current = requests.Last();
            held[1].SetResult(await google.GetPublicHolidayDatesAsync(current.First, current.Last));
            await WaitUntilAsync(() => Ink(march) == coral, "newly browsed March holiday is painted on its actual numeral");
            held[0].SetResult(new HashSet<DateOnly>());
            await DatePopupIdle(dialog);
            Check(calendar.DisplayDate.Month == 3 && Ink(march) == coral, "late response for February leaves March holiday colors intact");
            CheckNumerals("navigated start popup");
            picker.IsDropDownOpen = false;
            delay = false;
            var today = DateTime.Today;
            google.SetFixtureState(google.State with { Events = [Event(today, "공휴일")] });
            picker.SelectedDate = today;
            calendar = await OpenDatePopup(picker);
            var todayButton = PopupDay(calendar, today);
            Check(todayButton.IsToday && todayButton.IsSelected && Ink(today) == coral
                && Descendants<Border>(todayButton).Any(border => border.Name == "TodayMark" && border.IsVisible),
                "today and selection indicators coexist with a public holiday's red numeral");
        }
        finally
        {
            foreach (var pending in held) pending.TrySetCanceled();
            dialog.Close();
        }
    }
}
