using FinanceTools.Data;
using FinanceTools.Data.UserItems;
using FinanceTools.Services.Calculations;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;
using System.ComponentModel.DataAnnotations;

namespace FinanceTools.Components.Pages
{
    public partial class WFH_Ledger
    {
        private const decimal DefaultDailyHours = 7.5m;
        private const string RecurringDayNote = "Recurring";

        [Inject]
        private ApplicationDbContext DbContext { get; set; } = default!;

        [Inject]
        private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;

        [Inject]
        private UserManager<ApplicationUser> UserManager { get; set; } = default!;

        [Inject]
        private IJSRuntime JSRuntime { get; set; } = default!;

        private List<WorkFromHomeDay> days = [];
        private List<WorkFromHomePattern> patterns = [];
        private List<WorkFromHomeExclusion> exclusions = [];
        private int? selectedFinancialYearEndYear;
        private string? saveMessage;
        private string? errorMessage;
        private DateTime? editingDate;

        private DayHoursInputModel DayHoursInput { get; set; } = new();
        private PatternInputModel PatternInput { get; set; } = new();

        private List<CalendarMonthView> calendarMonths = [];
        private FinancialYearSummary? financialYearSummary;

        private static readonly DayOfWeek[] WeekdaysMondayFirst =
        [
            DayOfWeek.Monday,
            DayOfWeek.Tuesday,
            DayOfWeek.Wednesday,
            DayOfWeek.Thursday,
            DayOfWeek.Friday,
            DayOfWeek.Saturday,
            DayOfWeek.Sunday
        ];

        private int SelectedFinancialYearEndYear =>
            selectedFinancialYearEndYear ?? FinancialYear.EndYear(DateTime.Today);

        private IEnumerable<int> FinancialYearEndYears
        {
            get
            {
                int currentFinancialYear = FinancialYear.EndYear(DateTime.Today);
                return days
                    .Select(day => FinancialYear.EndYear(day.Date))
                    .Concat(new[] { currentFinancialYear })
                    .Distinct()
                    .OrderByDescending(year => year);
            }
        }

        protected override async Task OnInitializedAsync()
        {
            await LoadWorkFromHomeDataAsync();
        }

        private async Task LoadWorkFromHomeDataAsync()
        {
            ApplicationUser user = await GetCurrentUserAsync();
            days = await DbContext.WorkFromHomeDays
                .AsNoTracking()
                .Where(day => day.UserId == user.Id)
                .OrderBy(day => day.Date)
                .ToListAsync();
            patterns = await DbContext.WorkFromHomePatterns
                .AsNoTracking()
                .Where(pattern => pattern.UserId == user.Id)
                .ToListAsync();
            exclusions = await DbContext.WorkFromHomeExclusions
                .AsNoTracking()
                .Where(exclusion => exclusion.UserId == user.Id)
                .ToListAsync();

            selectedFinancialYearEndYear ??= FinancialYear.EndYear(DateTime.Today);
            if (selectedFinancialYearEndYear is int selectedYear
                && !FinancialYearEndYears.Contains(selectedYear))
            {
                selectedFinancialYearEndYear = FinancialYear.EndYear(DateTime.Today);
            }

            RefreshCalendar();
        }

        private void RefreshCalendar()
        {
            calendarMonths = BuildCalendarMonths();
            financialYearSummary = GetFinancialYearSummary(SelectedFinancialYearEndYear);
        }

        private async Task OnDayClicked(CalendarDayView day)
        {
            WorkFromHomeDay? recordedDay = days
                .FirstOrDefault(recorded => recorded.Date.Date == day.Date.Date);

            if (recordedDay is not null)
            {
                editingDate = day.Date.Date;
                DayHoursInput = new DayHoursInputModel { Hours = recordedDay.Hours, Note = recordedDay.Note };
                errorMessage = null;
                return;
            }

            // Not recorded yet: mark it, seeded from a recurring pattern when one applies.
            // A day flagged by a recurring pattern is recorded with its note prefilled.
            decimal hours = day.State == CalendarDayState.Recurring ? day.Hours : DefaultDailyHours;
            string? note = day.State == CalendarDayState.Recurring ? RecurringDayNote : null;
            await MarkDayAsync(day.Date.Date, hours, note);
        }

        private async Task OnDayRightClicked(CalendarDayView day)
        {
            // Right-click unflags the singular day: removes any explicit record and,
            // when a recurring pattern would otherwise flag the day, excludes this
            // date from that pattern — other days of the weekday stay flagged.
            if (day.State == CalendarDayState.Empty)
            {
                return;
            }

            WorkFromHomeDay? recordedDay = days
                .FirstOrDefault(recorded => recorded.Date.Date == day.Date.Date);
            bool patternApplies = patterns
                .Any(pattern => pattern.DayOfWeek == day.Date.DayOfWeek);

            string prompt;
            if (recordedDay is not null && patternApplies)
            {
                prompt = $"Unflag {day.Date:dddd d MMMM yyyy}? Its record will be removed and it will be excluded from your recurring {day.Date.DayOfWeek}s pattern.";
            }
            else if (recordedDay is not null)
            {
                prompt = $"Unflag {day.Date:dddd d MMMM yyyy}? Its work-from-home record will be removed.";
            }
            else
            {
                prompt = $"Unflag {day.Date:dddd d MMMM yyyy}? It will be excluded from your recurring {day.Date.DayOfWeek}s pattern; other {day.Date.DayOfWeek}s stay flagged.";
            }

            bool confirmed = await JSRuntime.InvokeAsync<bool>("confirm", prompt);
            if (!confirmed)
            {
                return;
            }

            await UnflagDayAsync(day.Date);
        }

        private async Task UnflagDayAsync(DateTime date)
        {
            ApplicationUser user = await GetCurrentUserAsync();

            // Remove any explicit record for the date…
            WorkFromHomeDay? dayToRemove = await DbContext.WorkFromHomeDays
                .SingleOrDefaultAsync(recorded => recorded.UserId == user.Id && recorded.Date == date);
            if (dayToRemove is not null)
            {
                DbContext.WorkFromHomeDays.Remove(dayToRemove);
            }

            // …and exclude the date from its weekday's recurring pattern, so the
            // unflag sticks without disturbing the other days of that weekday.
            bool patternApplies = patterns
                .Any(pattern => pattern.DayOfWeek == date.DayOfWeek);
            if (patternApplies)
            {
                bool alreadyExcluded = await DbContext.WorkFromHomeExclusions
                    .AnyAsync(exclusion => exclusion.UserId == user.Id && exclusion.Date == date);
                if (!alreadyExcluded)
                {
                    DbContext.WorkFromHomeExclusions.Add(new WorkFromHomeExclusion
                    {
                        UserId = user.Id,
                        Date = date
                    });
                }
            }

            await DbContext.SaveChangesAsync();
            saveMessage = $"Work from home unflagged for {date:dddd d MMMM yyyy}.";
            errorMessage = null;
            await LoadWorkFromHomeDataAsync();
        }

        private async Task MarkDayAsync(DateTime date, decimal hours, string? note = null)
        {
            ApplicationUser user = await GetCurrentUserAsync();
            bool alreadyRecorded = await DbContext.WorkFromHomeDays
                .AnyAsync(day => day.UserId == user.Id && day.Date == date);

            if (alreadyRecorded)
            {
                await LoadWorkFromHomeDataAsync();
                WorkFromHomeDay? recordedDay = days.FirstOrDefault(day => day.Date.Date == date);
                if (recordedDay is not null)
                {
                    editingDate = date;
                    DayHoursInput = new DayHoursInputModel { Hours = recordedDay.Hours, Note = recordedDay.Note };
                }
                return;
            }

            // Recording a day clears any stale exclusion for that date.
            WorkFromHomeExclusion? staleExclusion = await DbContext.WorkFromHomeExclusions
                .SingleOrDefaultAsync(exclusion => exclusion.UserId == user.Id && exclusion.Date == date);
            if (staleExclusion is not null)
            {
                DbContext.WorkFromHomeExclusions.Remove(staleExclusion);
            }

            DbContext.WorkFromHomeDays.Add(new WorkFromHomeDay
            {
                UserId = user.Id,
                Date = date,
                Hours = hours,
                Note = note
            });
            await DbContext.SaveChangesAsync();
            saveMessage = $"Work from home recorded for {date:dddd d MMMM yyyy}.";
            errorMessage = null;
            await LoadWorkFromHomeDataAsync();
        }

        private async Task SaveEditedDay()
        {
            if (editingDate is not DateTime date)
            {
                return;
            }

            ApplicationUser user = await GetCurrentUserAsync();
            WorkFromHomeDay? dayToEdit = await DbContext.WorkFromHomeDays
                .SingleOrDefaultAsync(day => day.UserId == user.Id && day.Date == date);

            if (dayToEdit is null)
            {
                errorMessage = "That day is no longer recorded.";
                return;
            }

            dayToEdit.Hours = DayHoursInput.Hours;
            dayToEdit.Note = string.IsNullOrWhiteSpace(DayHoursInput.Note) ? null : DayHoursInput.Note.Trim();
            await DbContext.SaveChangesAsync();
            saveMessage = $"Work-from-home record updated for {date:dddd d MMMM yyyy}.";
            errorMessage = null;
            editingDate = null;
            await LoadWorkFromHomeDataAsync();
        }

        private async Task RemoveEditedDay()
        {
            if (editingDate is not DateTime date)
            {
                return;
            }

            bool confirmed = await JSRuntime.InvokeAsync<bool>(
                "confirm",
                $"Remove the work-from-home record for {date:dddd d MMMM yyyy}?");
            if (!confirmed)
            {
                return;
            }

            await DeleteRecordedDayAsync(date);
        }

        private async Task DeleteRecordedDayAsync(DateTime date)
        {
            ApplicationUser user = await GetCurrentUserAsync();
            WorkFromHomeDay? dayToRemove = await DbContext.WorkFromHomeDays
                .SingleOrDefaultAsync(day => day.UserId == user.Id && day.Date == date);
            if (dayToRemove is null)
            {
                return;
            }

            DbContext.WorkFromHomeDays.Remove(dayToRemove);
            await DbContext.SaveChangesAsync();
            saveMessage = $"Work-from-home record removed for {date:dddd d MMMM yyyy}.";
            errorMessage = null;
            if (editingDate == date)
            {
                editingDate = null;
            }
            await LoadWorkFromHomeDataAsync();
        }

        private void CancelEdit()
        {
            editingDate = null;
        }

        private async Task AddOrUpdatePattern()
        {
            ApplicationUser user = await GetCurrentUserAsync();
            WorkFromHomePattern? existingPattern = await DbContext.WorkFromHomePatterns
                .SingleOrDefaultAsync(pattern => pattern.UserId == user.Id && pattern.DayOfWeek == PatternInput.DayOfWeek);

            if (existingPattern is null)
            {
                DbContext.WorkFromHomePatterns.Add(new WorkFromHomePattern
                {
                    UserId = user.Id,
                    DayOfWeek = PatternInput.DayOfWeek,
                    Hours = PatternInput.Hours
                });
                saveMessage = $"Recurring work-from-home day added for {PatternInput.DayOfWeek}s.";
            }
            else
            {
                existingPattern.Hours = PatternInput.Hours;
                saveMessage = $"Recurring work-from-home day updated for {PatternInput.DayOfWeek}s.";
            }

            await DbContext.SaveChangesAsync();
            errorMessage = null;
            await LoadWorkFromHomeDataAsync();
        }

        private async Task RemovePattern(WorkFromHomePattern pattern)
        {
            bool confirmed = await JSRuntime.InvokeAsync<bool>(
                "confirm",
                $"Remove the recurring work-from-home day for {pattern.DayOfWeek}s?");
            if (!confirmed)
            {
                return;
            }

            await DeletePatternAsync(pattern);
        }

        private async Task DeletePatternAsync(WorkFromHomePattern pattern)
        {
            ApplicationUser user = await GetCurrentUserAsync();
            WorkFromHomePattern? patternToRemove = await DbContext.WorkFromHomePatterns
                .SingleOrDefaultAsync(existingPattern => existingPattern.Id == pattern.Id && existingPattern.UserId == user.Id);
            if (patternToRemove is null)
            {
                return;
            }

            DbContext.WorkFromHomePatterns.Remove(patternToRemove);
            await DbContext.SaveChangesAsync();
            saveMessage = "Recurring work-from-home day removed.";
            errorMessage = null;
            await LoadWorkFromHomeDataAsync();
        }

        private List<CalendarMonthView> BuildCalendarMonths()
        {
            int financialYearEndYear = SelectedFinancialYearEndYear;
            Dictionary<DayOfWeek, decimal> patternHoursByWeekday = patterns
                .GroupBy(pattern => pattern.DayOfWeek)
                .ToDictionary(group => group.Key, group => group.First().Hours);
            HashSet<DateTime> excludedDates = exclusions
                .Select(exclusion => exclusion.Date.Date)
                .ToHashSet();

            List<CalendarMonthView> months = [];
            for (int month = 7; month <= 12; month++)
            {
                months.Add(BuildMonth(financialYearEndYear - 1, month, patternHoursByWeekday, excludedDates));
            }
            for (int month = 1; month <= 6; month++)
            {
                months.Add(BuildMonth(financialYearEndYear, month, patternHoursByWeekday, excludedDates));
            }
            return months;
        }

        private CalendarMonthView BuildMonth(int year, int month, Dictionary<DayOfWeek, decimal> patternHoursByWeekday, HashSet<DateTime> excludedDates)
        {
            DateTime firstDayOfMonth = new DateTime(year, month, 1);
            int leadingBlankDays = ((int)firstDayOfMonth.DayOfWeek + 6) % 7;
            int daysInMonth = DateTime.DaysInMonth(year, month);

            List<CalendarDayView> dayViews = [];
            for (int dayNumber = 1; dayNumber <= daysInMonth; dayNumber++)
            {
                DateTime date = new DateTime(year, month, dayNumber);
                WorkFromHomeDay? recordedDay = days.FirstOrDefault(day => day.Date.Date == date);

                CalendarDayState state;
                decimal hours;
                string? note;
                if (recordedDay is not null)
                {
                    state = CalendarDayState.Recorded;
                    hours = recordedDay.Hours;
                    note = recordedDay.Note;
                }
                else if (excludedDates.Contains(date))
                {
                    state = CalendarDayState.Empty;
                    hours = 0m;
                    note = null;
                }
                else if (patternHoursByWeekday.TryGetValue(date.DayOfWeek, out decimal patternHours))
                {
                    state = CalendarDayState.Recurring;
                    hours = patternHours;
                    note = RecurringDayNote;
                }
                else
                {
                    state = CalendarDayState.Empty;
                    hours = 0m;
                    note = null;
                }

                dayViews.Add(new CalendarDayView(date, dayNumber, state, hours, note));
            }

            return new CalendarMonthView
            {
                Title = firstDayOfMonth.ToString("MMMM yyyy"),
                LeadingBlankDays = leadingBlankDays,
                Days = dayViews
            };
        }

        private FinancialYearSummary GetFinancialYearSummary(int financialYearEndYear)
        {
            DateTime start = new DateTime(financialYearEndYear - 1, 7, 1);
            DateTime end = new DateTime(financialYearEndYear, 6, 30);

            List<WorkFromHomeDay> recordedDays = days
                .Where(day => day.Date.Date >= start && day.Date.Date <= end)
                .ToList();

            HashSet<DateTime> recordedDates = recordedDays
                .Select(day => day.Date.Date)
                .ToHashSet();

            Dictionary<DayOfWeek, decimal> patternHoursByWeekday = patterns
                .GroupBy(pattern => pattern.DayOfWeek)
                .ToDictionary(group => group.Key, group => group.First().Hours);
            HashSet<DateTime> excludedDates = exclusions
                .Select(exclusion => exclusion.Date.Date)
                .ToHashSet();

            int recurringDays = 0;
            decimal recurringHours = 0m;
            for (DateTime date = start; date <= end; date = date.AddDays(1))
            {
                if (recordedDates.Contains(date) || excludedDates.Contains(date))
                {
                    continue;
                }
                if (patternHoursByWeekday.TryGetValue(date.DayOfWeek, out decimal patternHours))
                {
                    recurringDays++;
                    recurringHours += patternHours;
                }
            }

            decimal recordedHours = recordedDays.Sum(day => day.Hours);

            return new FinancialYearSummary(
                FinancialYear.Label(financialYearEndYear),
                recordedDays.Count,
                recordedHours,
                recurringDays,
                recurringHours);
        }

        private static string DayButtonClasses(CalendarDayView day)
        {
            string stateClass = day.State switch
            {
                CalendarDayState.Recorded => "wfh-day-recorded",
                CalendarDayState.Recurring => "wfh-day-recurring",
                _ => "wfh-day-empty"
            };

            return day.Date.Date == DateTime.Today
                ? $"wfh-day {stateClass} wfh-day-today"
                : $"wfh-day {stateClass}";
        }

        private static string DayAriaLabel(CalendarDayView day)
        {
            return day.Date.ToString("dddd d MMMM yyyy");
        }

        private static string? DayTooltip(CalendarDayView day)
        {
            return day.Note;
        }

        private async Task<ApplicationUser> GetCurrentUserAsync()
        {
            AuthenticationState authenticationState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            return await UserManager.GetUserAsync(authenticationState.User)
                ?? throw new InvalidOperationException("The authenticated user could not be loaded.");
        }

        private enum CalendarDayState
        {
            Empty,
            Recorded,
            Recurring
        }

        private sealed record CalendarDayView(DateTime Date, int DayNumber, CalendarDayState State, decimal Hours, string? Note);

        private sealed class CalendarMonthView
        {
            public string Title { get; init; } = string.Empty;
            public int LeadingBlankDays { get; init; }
            public IReadOnlyList<CalendarDayView> Days { get; init; } = [];
        }

        private sealed record FinancialYearSummary(
            string Label,
            int RecordedDayCount,
            decimal RecordedHours,
            int RecurringDayCount,
            decimal RecurringHours)
        {
            public decimal TotalHours => RecordedHours + RecurringHours;
            public int TotalDays => RecordedDayCount + RecurringDayCount;
        }

        private sealed class DayHoursInputModel
        {
            [Range(typeof(decimal), "0.01", "24")]
            public decimal Hours { get; set; }
            public string? Note { get; set; }
        }

        private sealed class PatternInputModel
        {
            public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;

            [Range(typeof(decimal), "0.01", "24")]
            public decimal Hours { get; set; } = DefaultDailyHours;
        }
    }
}