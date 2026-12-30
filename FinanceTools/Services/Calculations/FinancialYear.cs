namespace FinanceTools.Services.Calculations
{
    /// <summary>
    /// Australian financial-year helpers. Financial years run 1 July to 30 June
    /// and are named after the calendar year in which they end.
    /// </summary>
    public static class FinancialYear
    {
        /// <summary>
        /// Returns the calendar year in which the financial year containing
        /// <paramref name="date"/> ends: dates from 1 July onward belong to the
        /// financial year ending the following year.
        /// </summary>
        public static int EndYear(DateTime date) => date.Month >= 7 ? date.Year + 1 : date.Year;

        /// <summary>
        /// Display label for a financial year end year, e.g. 2027 → "FY 2026-27".
        /// </summary>
        public static string Label(int financialYearEndYear) => $"FY {financialYearEndYear - 1}-{financialYearEndYear % 100:00}";
    }
}