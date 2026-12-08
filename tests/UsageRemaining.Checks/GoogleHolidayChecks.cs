using System.Net.Http;
using System.Text.Json.Nodes;
using UsageRemaining.Widget.Models;
using UsageRemaining.Widget.Services;

namespace UsageRemaining.Checks;

internal static partial class GoogleCalendarChecks
{
    private static async Task PopupHolidayLookup(Action<bool, string> check)
    {
        const string holiday = "ko.south_korea#holiday@group.v.calendar.google.com";
        const string calendars = """{"items":[{"id":"fixture-calendar","summary":"Mine","accessRole":"owner","primary":true},{"id":"ko.south_korea#holiday@group.v.calendar.google.com","summary":"Holidays","accessRole":"reader","timeZone":"Asia/Seoul"},{"id":"en.usa#holiday@group.v.calendar.google.com","summary":"Unselected","accessRole":"reader"}]}""";
        const string cached = """{"items":[{"id":"span","description":"공휴일","start":{"date":"2026-11-09"},"end":{"date":"2026-11-12"}}],"nextSyncToken":"holiday-sync"}""";
        using var transport = new ScriptedHandler();
        using var http = new HttpClient(transport);
        var credentials = new MemoryCredentials { Value = MemoryCredentials.Fixture with { SelectedCalendarIds = ["fixture-calendar", holiday] } };
        using var service = new GoogleCalendarService(http, Configuration(), credentials);
        await service.InitializeAsync();
        var holidayPath = "calendars/" + Uri.EscapeDataString(holiday) + "/events";
        transport.Enqueue("GET", "users/me/calendarList", calendars);
        transport.Enqueue("GET", "calendars/fixture-calendar/events", """{"items":[],"nextSyncToken":"main-sync"}""");
        transport.Enqueue("GET", holidayPath, cached);
        await service.RefreshAsync(Start, End);
        var main = service.State;
        var days = await service.GetPublicHolidayDatesAsync(new(2026, 11, 10), new(2026, 11, 12));
        check(days.SetEquals([new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 11)]) && transport.Requests.Count == 3,
            "popup reuses main cache and clips public holidays to the requested inclusive range and exclusive Google end");

        const string firstPage = """{"items":[{"id":"spanning","description":"공휴일","start":{"date":"2026-12-30"},"end":{"date":"2027-01-03"}},{"id":"observance","description":"기념일","start":{"date":"2027-01-06"},"end":{"date":"2027-01-07"}}],"nextPageToken":"holiday-page-two"}""";
        const string secondPage = """{"items":[{"id":"last-day","description":"Public holiday","start":{"date":"2027-01-10"},"end":{"date":"2027-01-12"}}],"nextSyncToken":"popup-sync"}""";
        transport.Enqueue("GET", holidayPath, firstPage, inspect: request =>
        {
            var query = QueryFields(new Uri(request.Uri).Query.TrimStart('?'));
            check(query["timeMin"].StartsWith("2026-12-31T", StringComparison.Ordinal) && query["timeMax"].StartsWith("2027-01-12T", StringComparison.Ordinal),
                "popup queries its own range with room for source calendar offsets");
        });
        transport.Enqueue("GET", "pageToken=holiday-page-two", secondPage);
        days = await service.GetPublicHolidayDatesAsync(new(2027, 1, 1), new(2027, 1, 10));
        check(days.SetEquals([new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 2), new DateOnly(2027, 1, 10)]) && ReferenceEquals(service.State, main),
            "popup reads additional months from selected holiday calendars only and leaves the agenda and sync status intact");
        transport.Enqueue("GET", "users/me/calendarList", calendars);
        transport.Enqueue("GET", "syncToken=main-sync", """{"items":[],"nextSyncToken":"main-next"}""");
        transport.Enqueue("GET", "syncToken=holiday-sync", """{"items":[],"nextSyncToken":"holiday-next"}""");
        await service.RefreshAsync(Start, End);
        await service.SelectCalendarsAsync(["fixture-calendar"]);
        check((await service.GetPublicHolidayDatesAsync(DateOnly.MinValue, DateOnly.MaxValue)).Count == 0,
            "popup with no selected holiday source returns no holiday dates without additional HTTP");
        transport.AssertComplete(check);
    }

    private static void HolidayMapping(Action<bool, string> check)
    {
        const string mixed = "ko.south_korea#holiday@group.v.calendar.google.com";
        const string official = "en.south_korea.official#holiday@group.v.calendar.google.com";
        var calendar = new GoogleCalendarInfo { Id = mixed, Summary = "대한민국의 휴일", AccessRole = "reader" };
        GoogleCalendarEvent Parse(string description, string id = mixed, bool allDay = true) =>
            GoogleCalendarService.ParseEvent(calendar with { Id = id }, new JsonObject
            {
                ["id"] = "holiday-fixture", ["summary"] = "Synthetic holiday fixture", ["description"] = description,
                ["start"] = allDay ? new JsonObject { ["date"] = "2026-11-09" } : new JsonObject { ["dateTime"] = "2026-11-09T12:00:00+09:00" },
                ["end"] = allDay ? new JsonObject { ["date"] = "2026-11-12" } : new JsonObject { ["dateTime"] = "2026-11-09T13:00:00+09:00" }
            });
        check(new[] { mixed, official, "en.usa#holiday@group.v.calendar.google.com" }.All(GoogleHolidayCalendar.IsHolidayCalendar) &&
            new[] { "holiday", "personal@example.invalid", mixed + ".evil", "#holiday@group.v.calendar.google.com", "en..usa#holiday@group.v.calendar.google.com" }
                .All(id => !GoogleHolidayCalendar.IsHolidayCalendar(id)),
            "Google holiday source identity accepts supported sources and rejects ordinary or spoofed IDs");
        foreach (var description in new[] { "공휴일", "Public holiday", "Public holiday. To hide observances, open settings.", "<p>공휴일</p><p>설명</p>", "Public holiday (regional)" })
            check(GoogleHolidayCalendar.IsPublicHoliday(Parse(description)), "Google parsed public holiday category: " + description);
        foreach (var description in new[] { "기념일\n기념일을 숨기려면 Google Calendar 설정으로 이동하세요.", "기타 기념일", "Observance", "Other observance", "Observances", "Other observances" })
            check(!GoogleHolidayCalendar.IsPublicHoliday(Parse(description)) && !GoogleHolidayCalendar.IsPublicHoliday(Parse(description, official)),
                "Google observance category never becomes a public holiday: " + description.Split('\n')[0]);
        check(!GoogleHolidayCalendar.IsPublicHoliday(Parse("")) && GoogleHolidayCalendar.IsPublicHoliday(Parse("", official)),
            "Google unlabeled mixed holiday source stays neutral while public-only official source is inferred");
        check(!GoogleHolidayCalendar.IsPublicHoliday(Parse("공휴일", "readonly-calendar")) &&
            !GoogleHolidayCalendar.IsPublicHoliday(Parse("Public holiday", allDay: false)) &&
            !GoogleHolidayCalendar.IsPublicHoliday(Parse("Public holiday") with { Cancelled = true }),
            "Google personal read-only all-day events timed events and cancelled holidays do not turn dates red");
        var span = Parse("공휴일");
        check(!span.CanWrite && span.Description == "공휴일" &&
            CalendarEventPresentation.OccursOn(span, new(2026, 11, 11)) && !CalendarEventPresentation.OccursOn(span, new(2026, 11, 12)),
            "Google holiday parser preserves category read-only rights and exclusive multi-day end");
    }
}
