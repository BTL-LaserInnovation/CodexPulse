using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using UsageRemaining.Widget;
using UsageRemaining.Widget.Models;

namespace UsageRemaining.Checks;

internal static partial class Program
{
    private static async Task GoogleTimePickerChecks(MainWindow owner, IReadOnlyList<GoogleCalendarInfo> calendars)
    {
        var date = new DateTime(2026, 12, 31);
        GoogleEventDialogRequest? captured = null;
        var dialog = new GoogleEventDialog(calendars, null, DateOnly.FromDateTime(date), (request, _) =>
        {
            captured = request;
            throw new IOException("Fixture keeps editor open");
        }) { Owner = owner };
        dialog.Show();
        try
        {
            var start = (ComboBox)dialog.FindName("StartTimeInput");
            var end = (ComboBox)dialog.FindName("EndTimeInput");
            var startDate = (DatePicker)dialog.FindName("StartDateInput");
            var endDate = (DatePicker)dialog.FindName("EndDateInput");
            var allDay = (CheckBox)dialog.FindName("AllDayInput");
            var save = (Button)dialog.FindName("SaveButton");
            ((TextBox)dialog.FindName("TitleInput")).Text = "Time picker fixture";
            Task Idle() => dialog.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
            TextBox Editor(ComboBox field) => (TextBox)field.Template.FindName("PART_EditableTextBox", field);
            void TypeTime(ComboBox field, string value)
            {
                var editor = Editor(field);
                editor.Focus();
                editor.SelectAll();
                editor.SelectedText = value;
            }
            async Task<Popup> Open(ComboBox field)
            {
                field.IsDropDownOpen = true;
                await Idle();
                return (Popup)field.Template.FindName("PART_Popup", field);
            }
            async Task Choose(ComboBox field, string value)
            {
                await Open(field);
                var item = (ComboBoxItem)field.ItemContainerGenerator.ContainerFromItem(value);
                item.BringIntoView();
                await Idle();
                foreach (var (preview, bubble) in new[] { (Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent),
                    (Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent) })
                {
                    var input = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = preview };
                    item.RaiseEvent(input);
                    if (!input.Handled) { input.RoutedEvent = bubble; item.RaiseEvent(input); }
                }
                await Idle();
                Check(!field.IsDropDownOpen && field.Text == value, "clicking time list item commits " + value);
            }
            void KeyOnEditor(ComboBox field, Key key)
            {
                var editor = Editor(field);
                var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), Environment.TickCount, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                editor.RaiseEvent(input);
                if (!input.Handled) { input.RoutedEvent = Keyboard.KeyDownEvent; editor.RaiseEvent(input); }
            }
            async Task CheckOpeningPosition(ComboBox field, params string[] nearby)
            {
                var popup = await Open(field);
                var scroll = Descendants<ScrollViewer>(popup.Child).Single();
                var visibleNearby = nearby.Select(value => field.ItemContainerGenerator.ContainerFromItem(value)).OfType<ComboBoxItem>()
                    .Any(item => VisualBounds(item, scroll).Top >= -1 && VisualBounds(item, scroll).Bottom <= scroll.ActualHeight + 1);
                Check(popup.IsOpen && scroll.ScrollableHeight > 0 && scroll.VerticalOffset > 0 && visibleNearby,
                    "time popup opens with a complete option visible near " + field.Text);
                KeyOnEditor(field, Key.Escape);
                Check(!field.IsDropDownOpen && dialog.IsVisible, "Escape dismisses just the time list");
            }

            await Idle();
            Check(allDay.IsChecked == true && !start.IsVisible && !end.IsVisible, "new all-day event initially hides both time fields");
            allDay.IsChecked = false;
            await Idle();
            var options = Enumerable.Range(0, 48).Select(index => new TimeOnly(index / 2, index % 2 * 30)
                .ToString("HH:mm", CultureInfo.InvariantCulture)).ToArray();
            Check(new[] { start, end }.All(field => field.IsEditable && Editor(field).IsVisible &&
                field.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(options)),
                "both editable time fields list all 48 half-hour options from midnight through 23:30");
            Check(start.Text == "12:00" && end.Text == "12:30", "new timed event offers noon to twelve-thirty");
            await CheckOpeningPosition(start, "12:00");
            await CheckOpeningPosition(end, "12:30");
            TypeTime(start, "20:17");
            await CheckOpeningPosition(start, "20:00", "20:30");
            Check(start.Text == "20:17" && end.Text == "12:30", "typing and inspecting an off-grid start leaves both fields intact");
            await Open(start);
            TypeTime(start, "22:00");
            await Idle();
            if (start.IsDropDownOpen) KeyOnEditor(start, Key.Escape);
            Check(start.Text == "22:00" && end.Text == "12:30", "manual text entered with the time list open survives dismissal without adjusting the end");
            TypeTime(start, "25:11");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(captured is null && start.Text == "25:11" && end.Text == "12:30" && ((TextBlock)dialog.FindName("StatusText")).Text.Contains("HH:mm"),
                "invalid typed time stays editable and reports the expected format without saving");
            TypeTime(start, "13:00");
            TypeTime(end, "11:13");
            Check(start.Text == "13:00" && end.Text == "11:13", "direct time entry accepts both on-grid and off-grid values without adjusting the pair");
            TypeTime(end, "11:00");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(captured is null && start.Text == "13:00" && end.Text == "11:00" && ((TextBlock)dialog.FindName("StatusText")).Text.Length > 0,
                "typed half-hour values leave reversed times for save validation");

            await Choose(start, "13:00");
            Check(end.Text == "13:30", "choosing the displayed start repairs a reversed end");
            TypeTime(end, "13:09");
            await Choose(start, "13:00");
            Check(end.Text == "13:09", "choosing the start preserves a valid nine-minute event");
            TypeTime(end, "13:00");
            await Choose(start, "13:00");
            Check(end.Text == "13:30", "choosing an unchanged start repairs an equal end");
            await Choose(end, "13:00");
            Check(start.Text == "12:30", "choosing an equal end moves the start thirty minutes earlier");
            await Open(end);
            KeyOnEditor(end, Key.Down);
            KeyOnEditor(end, Key.Escape);
            await Idle();
            Check(!end.IsDropDownOpen && start.Text == "12:30" && end.Text == "13:00",
                $"cancelling keyboard navigation leaves the time pair intact (open={end.IsDropDownOpen}, start={start.Text}, end={end.Text})");
            await Open(end);
            KeyOnEditor(end, Key.Up);
            KeyOnEditor(end, Key.Enter);
            await Idle();
            Check(!end.IsDropDownOpen && end.Text == "12:30" && start.Text == "12:00",
                $"keyboard selection and Enter commit the end and adjust the start (open={end.IsDropDownOpen}, start={start.Text}, end={end.Text})");

            await Choose(end, "00:00");
            Check(startDate.SelectedDate == date.AddDays(-1) && start.Text == "23:30" && endDate.SelectedDate == date,
                "choosing midnight for the end moves the start to the preceding date");
            startDate.SelectedDate = date;
            await Choose(start, "23:30");
            Check(endDate.SelectedDate == date.AddDays(1) && end.Text == "00:00" && startDate.SelectedDate == date,
                "choosing 23:30 for the start moves the end across midnight into the next year");
            TypeTime(end, "00:07");
            await Choose(start, "23:00");
            Check(endDate.SelectedDate == date.AddDays(1) && end.Text == "00:07", "selection preserves an existing valid overnight end");
            TypeTime(start, "23:17");
            await Choose(end, "00:00");
            Check(startDate.SelectedDate == date && start.Text == "23:17", "selection preserves an existing valid overnight start");
            allDay.IsChecked = true;
            allDay.IsChecked = false;
            Check(start.Text == "23:17" && end.Text == "00:00", "toggling all-day retains the edited time pair");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(captured?.Event.Start?.LocalDateTime == date.AddHours(23).AddMinutes(17) &&
                captured.Event.End?.LocalDateTime == date.AddDays(1), "saving preserves typed minutes and the overnight end date");
        }
        finally { dialog.Close(); }
    }
}
