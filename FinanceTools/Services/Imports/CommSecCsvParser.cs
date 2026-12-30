using System.Globalization;
using System.Text;

namespace FinanceTools.Services.Imports
{
    /// <summary>
    /// Import status of a single parsed CSV row.
    /// </summary>
    public enum ImportRowStatus
    {
        /// <summary>Parsed cleanly and ready to import.</summary>
        Ready,
        /// <summary>Duplicates an earlier row in this file.</summary>
        Duplicate,
        /// <summary>A sell trade — this importer only creates buy events.</summary>
        SkippedSell,
        /// <summary>Skipped for another reason, e.g. a cancelled trade.</summary>
        SkippedRow,
        /// <summary>Could not be parsed.</summary>
        Error
    }

    /// <summary>
    /// One trade row parsed from a CommSec confirmations CSV. Header names are
    /// matched tolerantly (see <see cref="CommSecCsvParser"/>), because the
    /// exact column names vary between CommSec export types.
    /// </summary>
    public sealed record CommSecImportRow(
        string Symbol,
        string CompanyName,
        DateTime ContractDate,
        decimal Quantity,
        decimal Price,
        decimal Fee,
        ImportRowStatus Status,
        string? Message)
    {
        /// <summary>Total cost including brokerage: price × quantity + fee.</summary>
        public decimal TotalCost => Quantity * Price + Fee;
    }

    /// <summary>
    /// The result of parsing a CSV: every data row with its status, or a fatal
    /// error when the file could not be read or the header lacks required columns.
    /// </summary>
    public sealed record CommSecParseResult(List<CommSecImportRow> Rows, string? Error);

    /// <summary>
    /// Tolerant parser for CommSec confirmations CSV exports. Column headers are
    /// matched against alias lists (case- and punctuation-insensitive), because
    /// CommSec export column names vary. Buy rows become import rows; sell rows
    /// are skipped (this importer only creates buy events); rows mentioning
    /// "cancel" are skipped; identical symbol/date/quantity rows within the file
    /// are marked as duplicates. Parsing is pure — database duplicate checks
    /// happen in the caller.
    /// </summary>
    public static class CommSecCsvParser
    {
        private static readonly string[] SymbolAliases = ["stockcode", "ticker", "tickercode", "symbol", "securitycode", "code"];
        private static readonly string[] CompanyAliases = ["companyname", "company", "stockname", "securityname", "securitydescription", "name", "description"];
        private static readonly string[] DateAliases = ["tradedate", "transactiondate", "date", "settlementdate", "settledate", "dateoftrade"];
        private static readonly string[] QuantityAliases = ["units", "quantity", "shares", "qty", "sharesquantity", "numberofshares"];
        private static readonly string[] PriceAliases = ["price", "averageprice", "avgprice", "unitprice", "averagepriceperunit", "averagepurchaseprice", "pricepershare"];
        private static readonly string[] FeeAliases = ["brokerage", "brokeragefee", "fees", "fee", "commission", "totalbrokerage", "brokerfee"];
        private static readonly string[] DirectionAliases = ["action", "transaction", "transactiontype", "type", "side", "tradeaction", "orderaction", "buysell"];

        private static readonly string[] DateFormats =
        [
            "yyyy-MM-dd",
            "dd/MM/yyyy",
            "d/MM/yyyy",
            "dd-MM-yyyy",
            "dd MMM yyyy"
        ];

        public static CommSecParseResult Parse(string csvText)
        {
            csvText = csvText.TrimStart('\uFEFF');
            csvText = csvText.Replace("\r\n", "\n").Replace('\r', '\n');

            List<string[]> allRows = ReadRows(csvText);
            allRows = allRows.Where(row => row.Any(field => !string.IsNullOrWhiteSpace(field))).ToList();

            if (allRows.Count == 0)
            {
                return new CommSecParseResult([], "The file is empty.");
            }

            string[] header = allRows[0];
            int? symbolIndex = FindColumn(header, SymbolAliases);
            int? companyIndex = FindColumn(header, CompanyAliases);
            int? dateIndex = FindColumn(header, DateAliases);
            int? quantityIndex = FindColumn(header, QuantityAliases);
            int? priceIndex = FindColumn(header, PriceAliases);
            int? feeIndex = FindColumn(header, FeeAliases);
            int? directionIndex = FindColumn(header, DirectionAliases);

            List<string> missing = [];
            if (symbolIndex is null) missing.Add("symbol/stock code");
            if (dateIndex is null) missing.Add("trade date");
            if (quantityIndex is null) missing.Add("quantity/units");
            if (priceIndex is null) missing.Add("price");

            if (missing.Count > 0)
            {
                return new CommSecParseResult([],
                    $"Could not find columns for: {string.Join(", ", missing)}. Check the CSV header row.");
            }

            int highestRequiredIndex = Math.Max(symbolIndex!.Value,
                Math.Max(dateIndex!.Value, Math.Max(quantityIndex!.Value, priceIndex!.Value)));

            List<CommSecImportRow> rows = [];
            HashSet<(string Symbol, DateTime Date, decimal Quantity)> seen = [];

            for (int rowIndex = 1; rowIndex < allRows.Count; rowIndex++)
            {
                string[] fields = allRows[rowIndex];
                int rowNumber = rowIndex + 1; // 1-based, header is row 1

                if (fields.Length <= highestRequiredIndex)
                {
                    rows.Add(new CommSecImportRow("", "", default, 0, 0, 0,
                        ImportRowStatus.Error, $"Row {rowNumber}: only {fields.Length} column(s); expected at least {highestRequiredIndex + 1}."));
                    continue;
                }

                if (fields.Any(field => Normalize(field).Contains("cancel")))
                {
                    rows.Add(new CommSecImportRow("", "", default, 0, 0, 0,
                        ImportRowStatus.SkippedRow, $"Row {rowNumber}: cancelled trade row skipped."));
                    continue;
                }

                string symbol = Field(fields, symbolIndex!.Value).Trim().ToUpperInvariant();
                string company = Field(fields, companyIndex ?? -1).Trim();
                string dateText = Field(fields, dateIndex!.Value).Trim();
                string quantityText = Field(fields, quantityIndex!.Value).Trim();
                string priceText = Field(fields, priceIndex!.Value).Trim();
                string feeText = feeIndex is null ? "" : Field(fields, feeIndex.Value).Trim();

                if (directionIndex is not null)
                {
                    string direction = Normalize(Field(fields, directionIndex.Value));
                    if (direction.Length == 0 || IsBuyDirection(direction))
                    {
                        // No action given: treat the row as a buy.
                    }
                    else if (IsSellDirection(direction))
                    {
                        rows.Add(new CommSecImportRow(symbol, company, default, 0, 0, 0,
                            ImportRowStatus.SkippedSell, $"Row {rowNumber}: sell trades are not imported."));
                        continue;
                    }
                    else
                    {
                        rows.Add(new CommSecImportRow(symbol, company, default, 0, 0, 0,
                            ImportRowStatus.Error, $"Row {rowNumber}: unrecognised action '{Field(fields, directionIndex.Value)}'."));
                        continue;
                    }
                }

                if (string.IsNullOrWhiteSpace(symbol))
                {
                    rows.Add(new CommSecImportRow("", company, default, 0, 0, 0,
                        ImportRowStatus.Error, $"Row {rowNumber}: symbol is missing."));
                    continue;
                }

                if (!TryParseDate(dateText, out DateTime contractDate))
                {
                    rows.Add(new CommSecImportRow(symbol, company, default, 0, 0, 0,
                        ImportRowStatus.Error, $"Row {rowNumber}: could not parse date '{dateText}'."));
                    continue;
                }

                if (!TryParseDecimal(quantityText, out decimal quantity) || quantity <= 0)
                {
                    rows.Add(new CommSecImportRow(symbol, company, contractDate, 0, 0, 0,
                        ImportRowStatus.Error, $"Row {rowNumber}: could not parse quantity '{quantityText}'."));
                    continue;
                }

                if (!TryParseDecimal(priceText, out decimal price) || price <= 0)
                {
                    rows.Add(new CommSecImportRow(symbol, company, contractDate, quantity, 0, 0,
                        ImportRowStatus.Error, $"Row {rowNumber}: could not parse price '{priceText}'."));
                    continue;
                }

                decimal fee = 0m;
                if (!string.IsNullOrWhiteSpace(feeText))
                {
                    if (!TryParseDecimal(feeText, out fee) || fee < 0)
                    {
                        rows.Add(new CommSecImportRow(symbol, company, contractDate, quantity, price, 0,
                            ImportRowStatus.Error, $"Row {rowNumber}: could not parse fee '{feeText}'."));
                        continue;
                    }
                }

                if (!seen.Add((symbol, contractDate.Date, quantity)))
                {
                    rows.Add(new CommSecImportRow(symbol, company, contractDate, quantity, price, fee,
                        ImportRowStatus.Duplicate, $"Row {rowNumber}: duplicate of an earlier row in this file."));
                    continue;
                }

                rows.Add(new CommSecImportRow(symbol, company, contractDate, quantity, price, fee,
                    ImportRowStatus.Ready, null));
            }

            return new CommSecParseResult(rows, null);
        }

        private static bool IsBuyDirection(string normalized) =>
            normalized.Contains("buy") || normalized.Contains("acquir") || normalized.Contains("purchas") || normalized == "b";

        private static bool IsSellDirection(string normalized) =>
            normalized.Contains("sell") || normalized.Contains("dispos") || normalized.Contains("sold") || normalized == "s";

        private static string Normalize(string value)
        {
            StringBuilder sb = new();
            foreach (char c in value)
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }
            return sb.ToString();
        }

        private static int? FindColumn(string[] header, string[] aliases)
        {
            for (int i = 0; i < header.Length; i++)
            {
                string normalized = Normalize(header[i]);
                if (aliases.Contains(normalized))
                {
                    return i;
                }
            }
            return null;
        }

        private static string Field(string[] fields, int index) =>
            index >= 0 && index < fields.Length ? fields[index] : string.Empty;

        private static bool TryParseDecimal(string value, out decimal result)
        {
            string cleaned = value.Replace(",", "").Replace("$", "").Replace(" ", "").Replace("\u00A0", "");
            return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
        }

        private static bool TryParseDate(string value, out DateTime date)
        {
            if (DateTime.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                return true;
            }
            return DateTime.TryParse(value, CultureInfo.GetCultureInfo("en-AU"), DateTimeStyles.None, out date);
        }

        /// <summary>
        /// Minimal RFC-4180-style CSV reader: quoted fields (with "" escapes and
        /// embedded commas/newlines), comma separators, LF/CRLF row endings.
        /// </summary>
        private static List<string[]> ReadRows(string text)
        {
            List<string[]> rows = [];
            List<string> fields = [];
            StringBuilder field = new();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '\n')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    rows.Add(fields.ToArray());
                    fields.Clear();
                }
                else
                {
                    field.Append(c);
                }
            }

            if (fields.Count > 0 || field.Length > 0)
            {
                fields.Add(field.ToString());
                rows.Add(fields.ToArray());
            }

            return rows;
        }
    }
}