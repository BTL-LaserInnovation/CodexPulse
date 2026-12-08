using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using UsageRemaining.Widget;
using UsageRemaining.Widget.Services;

namespace UsageRemaining.Checks;

internal static partial class Program
{
    private static void CheckCalendarDayGestures(MainWindow window, FakeGoogleCalendarService google)
    {
        var days = (UniformGrid)window.FindName("DaysPanel");
        var toggle = (Button)window.FindName("CalendarCollapseButton");
        var overlay = (Canvas)window.FindName("GoogleCalendarOverlay");
        var mouse = new CalendarFixtureMouse(window);
        var originalState = google.State;
        var originalDate = WindowField<DateTime>(window, "selectedDate");
        var connects = google.Connects;
        var browserCalls = google.BrowserCallbacks;
        var dialogs = new List<(Type Type, DateTime? Start, DateTime? End, string? Title)>();
        var closeDialogs = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        closeDialogs.Tick += (_, _) =>
        {
            foreach (var dialog in window.OwnedWindows.Cast<Window>().Where(value => value.IsVisible).ToArray())
            {
                dialogs.Add((dialog.GetType(), (dialog.FindName("StartDateInput") as DatePicker)?.SelectedDate,
                    (dialog.FindName("EndDateInput") as DatePicker)?.SelectedDate, (dialog.FindName("TitleInput") as TextBox)?.Text));
                dialog.Close();
            }
        };

        var anchor = new DateTime(2026, 12, 30);
        var spillover = new DateTime(2027, 1, 2);
        var overlayDate = new DateTime(2027, 1, 30);
        var singleEvent = FakeGoogleCalendarService.Event("gesture-icon", "Gesture overlay fixture",
            DateOnly.FromDateTime(overlayDate), DateOnly.FromDateTime(overlayDate.AddDays(1)));
        var writable = originalState with { Events = [singleEvent] };
        Button Day(DateTime date) => days.Children.OfType<Button>().Single(button => Equals(button.Tag, date));
        DateTime Selected() => WindowField<DateTime>(window, "selectedDate");

        void CheckPair(DateTime date, bool expectEditor, string name, bool overReflowedIcon = false)
        {
            SelectFixtureWeek(window, anchor);
            var first = Day(date);
            var point = first.TranslatePoint(new Point(overReflowedIcon ? first.ActualWidth - 10 : first.ActualWidth / 2, 6), window);
            dialogs.Clear();
            mouse.Click(point, beginGesture: true);
            window.UpdateLayout();
            Check(Selected() == date && dialogs.Count == 0 && !days.Children.Contains(first),
                name + " single click selects the date and redraws the grid without a dialog");
            if (overReflowedIcon)
                Check(window.InputHitTest(point) is DependencyObject target && overlay.IsAncestorOf(target),
                    name + " month change places an existing Google event icon under the pointer");
            mouse.Click(point, beginGesture: false);
            window.UpdateLayout();
            Check(Selected() == date && (expectEditor
                ? dialogs.Count == 1 && dialogs[0] == (typeof(GoogleEventDialog), date, date, "")
                : dialogs.Count == 0), name + " double-click preserves the original date and opens the expected number of new-event editors");
        }

        closeDialogs.Start();
        try
        {
            google.SetFixtureState(writable);
            CheckPair(anchor.AddDays(1), true, "month");
            CheckPair(spillover, true, "month crossing into a new year", overReflowedIcon: true);
            var icon = overlay.Children.OfType<Button>().Single();
            var iconPoint = icon.TranslatePoint(new Point(icon.ActualWidth / 2, icon.ActualHeight / 2), window);
            dialogs.Clear();
            mouse.Click(iconPoint, beginGesture: true);
            window.UpdateLayout();
            mouse.Click(iconPoint, beginGesture: false);
            Check(Selected() == overlayDate && WindowField<string>(window, "selectedGoogleEvent") == CalendarEventPresentation.Key(singleEvent)
                && dialogs.Count == 0, "direct double-click on the Google overlay selects the existing event");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckPair(spillover, true, "week crossing into a new year");
            dialogs.Clear();
            var keyboardDate = anchor.AddDays(1);
            var keyboardButton = Day(keyboardDate);
            keyboardButton.Focus();
            foreach (var routedEvent in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                keyboardButton.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                    Environment.TickCount, Key.Space) { RoutedEvent = routedEvent });
            Check(Selected() == keyboardDate && dialogs.Count == 0, "Space on a focused day selects the date without opening an editor");
            google.SetFixtureState(writable with { Connected = false });
            CheckPair(spillover, false, "disconnected week");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            google.SetFixtureState(writable with { Calendars = writable.Calendars.Where(calendar => !calendar.CanWrite).ToArray() });
            CheckPair(spillover, false, "read-only month crossing into a new year", overReflowedIcon: true);
            Check(google.Connects == connects && google.BrowserCallbacks == browserCalls,
                "calendar date gestures never start account authorization");
        }
        finally
        {
            closeDialogs.Stop();
            google.SetFixtureState(originalState);
            SelectFixtureWeek(window, originalDate);
        }
    }

    private sealed class CalendarFixtureMouse(Window window)
    {
        // WPF exposes routed mouse events publicly, but accepts positioned mouse reports through internal types.
        // Stage those reports on this fixture's dispatcher so WPF performs hit testing and counts the clicks.
        private static readonly Assembly InputAssembly = typeof(Mouse).Assembly;
        private static readonly Type Actions = InputAssembly.GetType("System.Windows.Input.RawMouseActions", true)!;
        private static readonly object Foreground = Enum.Parse(InputAssembly.GetType("System.Windows.Input.InputMode", true)!, "Foreground");
        private const BindingFlags Constructors = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly ConstructorInfo Report = InputAssembly.GetType("System.Windows.Input.RawMouseInputReport", true)!.GetConstructors(Constructors).Single();
        private static readonly ConstructorInfo ReportArgs = InputAssembly.GetType("System.Windows.Input.InputReportEventArgs", true)!.GetConstructors(Constructors).Single();
        private static readonly RoutedEvent PreviewReport = (RoutedEvent)typeof(InputManager)
            .GetField("PreviewInputReportEvent", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
        private int timestamp = 100_000;

        public void Click(Point point, bool beginGesture)
        {
            var source = PresentationSource.FromVisual(window) ?? throw new InvalidOperationException("Missing fixture presentation source");
            var pixels = source.CompositionTarget.TransformToDevice.Transform(point);
            if (beginGesture) timestamp += 10_000;
            void Send(string actions)
            {
                var report = Report.Invoke([Foreground, ++timestamp, source, Enum.Parse(Actions, actions),
                    (int)Math.Round(pixels.X), (int)Math.Round(pixels.Y), 0, IntPtr.Zero]);
                var args = (InputEventArgs)ReportArgs.Invoke([null, report]);
                args.RoutedEvent = PreviewReport;
                InputManager.Current.ProcessInput(args);
            }
            var initialKeys = new byte[256];
            if (!GetKeyboardState(initialKeys)) throw new InvalidOperationException("Cannot read fixture thread keyboard state");
            var keys = (byte[])initialKeys.Clone();
            try
            {
                Send("Activate, AbsoluteMove");
                // ButtonBase reads the left-button state from the UI thread's private input queue.
                keys[1] = 128;
                if (!SetKeyboardState(keys)) throw new InvalidOperationException("Cannot press fixture mouse button");
                Send("Button1Press");
                Send("AbsoluteMove");
                keys[1] = 0;
                if (!SetKeyboardState(keys)) throw new InvalidOperationException("Cannot release fixture mouse button");
                Send("Button1Release");
            }
            finally
            {
                if (!SetKeyboardState(initialKeys)) throw new InvalidOperationException("Cannot restore fixture thread keyboard state");
            }
        }

        [DllImport("user32.dll")]
        private static extern bool GetKeyboardState([Out] byte[] state);

        [DllImport("user32.dll")]
        private static extern bool SetKeyboardState(byte[] state);
    }
}
