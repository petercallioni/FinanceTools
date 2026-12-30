namespace FinanceTools.Services.Calculations
{
    /// <summary>
    /// Chart maths shared by the price-movement charts: indexing a series so its
    /// first recorded price sits at 100, and picking human-friendly axis bounds.
    /// </summary>
    public static class PriceChartMath
    {
        /// <summary>
        /// Indexes <paramref name="price"/> so the series' first price sits at
        /// 100. Callers must ensure <paramref name="firstPrice"/> is positive.
        /// </summary>
        public static decimal IndexTo100(decimal price, decimal firstPrice) =>
            Math.Round(price / firstPrice * 100m, 2);

        /// <summary>
        /// Chooses human-friendly axis bounds and a step so gridlines land on
        /// round numbers.
        /// </summary>
        public static (double Min, double Max, double Step) NiceAxis(double min, double max, int targetTicks)
        {
            if (max - min <= 0)
            {
                min -= 5;
                max += 5;
            }

            double range = max - min;
            double rawStep = range / Math.Max(targetTicks, 1);
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(rawStep)));
            double residual = rawStep / magnitude;
            double niceStep = residual switch
            {
                <= 1 => magnitude,
                <= 2 => 2 * magnitude,
                <= 5 => 5 * magnitude,
                _ => 10 * magnitude
            };

            double niceMin = Math.Floor(min / niceStep) * niceStep;
            double niceMax = Math.Ceiling(max / niceStep) * niceStep;
            return (niceMin, niceMax, niceStep);
        }
    }
}