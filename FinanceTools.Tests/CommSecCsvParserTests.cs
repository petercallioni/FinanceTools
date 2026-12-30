using FinanceTools.Services.Imports;

namespace FinanceTools.Tests;

/// <summary>
/// Tests for the tolerant CommSec confirmations CSV parser.
/// The parser is pure (no database), so every behaviour is exercised here;
/// database duplicate checking lives in Shares_Import and is covered by the
/// page sweep instead.
/// </summary>
public class CommSecCsvParserTests
{
    private const string Header = "Stock Code,Company Name,Trade Date,Units,Price,Brokerage,Action";

    private static CommSecParseResult Parse(params string[] dataRows)
        => CommSecCsvParser.Parse(Header + "\n" + string.Join("\n", dataRows));

    // ---------- happy path ----------

    [Fact]
    public void SimpleBuyRow_IsReady()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy");

        Assert.Null(result.Error);
        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Ready, row.Status);
        Assert.Equal("SKS", row.Symbol);
        Assert.Equal("Sky Supply", row.CompanyName);
        Assert.Equal(new DateTime(2026, 11, 5), row.ContractDate);
        Assert.Equal(100m, row.Quantity);
        Assert.Equal(2.50m, row.Price);
        Assert.Equal(5.00m, row.Fee);
        Assert.Equal(255.00m, row.TotalCost); // 100 * 2.50 + 5.00
        Assert.Null(row.Message);
    }

    [Fact]
    public void SymbolIsUpperCased()
    {
        var result = Parse("sks,Sky Supply,2026-11-05,100,2.50,5.00,Buy");

        Assert.Equal("SKS", Assert.Single(result.Rows).Symbol);
    }

    [Fact]
    public void MultipleRowsKeepOrder()
    {
        var result = Parse(
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy",
            "OOO,Oil Ooo,2026-11-06,23,8.75,0.00,Buy",
            "XJO,Index,2026-11-07,1,9061.30,0.00,Buy");

        Assert.Equal(3, result.Rows.Count);
        Assert.Equal(["SKS", "OOO", "XJO"], result.Rows.Select(row => row.Symbol).ToArray());
    }

    // ---------- header aliases ----------

    [Theory]
    [InlineData("Ticker,Ticker Name,Transaction Date,Quantity,Average Price,Brokerage Fee,Transaction Type")]
    [InlineData("Symbol,Security Name,Date,Shares,Unit Price,Commission,Side")]
    [InlineData("Security Code,Description,Trade Date,Number Of Shares,Average Price Per Unit,Fees,Order Action")]
    [InlineData("Code,Name,Settlement Date,Units,Price,BrokerFee,BuySell")]
    public void AlternateHeaders_AreRecognised(string header)
    {
        var result = CommSecCsvParser.Parse(header + "\nSKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy");

        Assert.Null(result.Error);
        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Ready, row.Status);
        Assert.Equal(new DateTime(2026, 11, 5), row.ContractDate);
    }

    [Fact]
    public void HeaderMatching_IsCaseAndPunctuationInsensitive()
    {
        var result = CommSecCsvParser.Parse(
            "\"stock-code\",\"company name\",\"trade-date\",\"units\",\"price\",\"brokerage-fee\",\"action\"\n" +
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy");

        Assert.Null(result.Error);
        Assert.Equal(ImportRowStatus.Ready, Assert.Single(result.Rows).Status);
    }

    [Fact]
    public void SettlementDate_IsUsedAsDateFallback()
    {
        // No trade-date column at all; settlement date carries the date.
        var result = CommSecCsvParser.Parse(
            "Stock Code,Company Name,Settlement Date,Units,Price,Brokerage,Action\n" +
            "SKS,Sky Supply,05/11/2026,100,2.50,5.00,Buy");

        Assert.Null(result.Error);
        Assert.Equal(new DateTime(2026, 11, 5), Assert.Single(result.Rows).ContractDate);
    }

    [Fact]
    public void MissingOptionalColumns_StillParse()
    {
        // No company name and no action column: symbol, date, quantity, price
        // are the only required fields.
        var result = CommSecCsvParser.Parse(
            "Stock Code,Trade Date,Units,Price,Brokerage\n" +
            "SKS,2026-11-05,100,2.50,5.00");

        Assert.Null(result.Error);
        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Ready, row.Status);
        Assert.Equal("", row.CompanyName);
        Assert.Equal(5.00m, row.Fee);
    }

    [Fact]
    public void FeeColumnOmitted_FeeIsZero()
    {
        var result = CommSecCsvParser.Parse(
            "Stock Code,Company Name,Trade Date,Units,Price,Action\n" +
            "SKS,Sky Supply,2026-11-05,100,2.50,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(0m, row.Fee);
        Assert.Equal(250.00m, row.TotalCost);
    }

    [Fact]
    public void FeeBlankInRow_FeeIsZero()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05,100,2.50,,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Ready, row.Status);
        Assert.Equal(0m, row.Fee);
    }

    // ---------- date formats ----------

    [Theory]
    [InlineData("2026-11-05")]
    [InlineData("05/11/2026")]
    [InlineData("5/11/2026")]
    [InlineData("05-11-2026")]
    [InlineData("05 Nov 2026")]
    [InlineData("  2026-11-05  ")]
    public void SupportedDateFormats_Parse(string dateText)
    {
        var result = Parse($"SKS,Sky Supply,{dateText},100,2.50,5.00,Buy");

        Assert.Equal(new DateTime(2026, 11, 5), Assert.Single(result.Rows).ContractDate);
    }

    [Fact]
    public void UnparseableDate_IsRowError()
    {
        var result = Parse("SKS,Sky Supply,not-a-date,100,2.50,5.00,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Error, row.Status);
        Assert.Contains("date", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- numerics ----------

    [Theory]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("$2.50", 2.50)]
    [InlineData("1 234", 1234)]
    [InlineData("2,500", 2500)]
    public void CommaAndCurrencyNumbers_Parse(string numberText, decimal expected)
    {
        var result = CommSecCsvParser.Parse(
            "Stock Code,Company Name,Trade Date,Units,Price,Brokerage,Action\n" +
            $"SKS,Sky Supply,2026-11-05,1,\"{numberText}\",0.00,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Ready, row.Status);
        Assert.Equal(expected, row.Price);
    }

    [Fact]
    public void LargeQuantityAndPrice_Parse()
    {
        var result = Parse("XJO,Index,2026-11-05,10000,1234.5678,19.95,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(10000m, row.Quantity);
        Assert.Equal(1234.5678m, row.Price);
    }

    [Theory]
    [InlineData("0")]      // zero quantity
    [InlineData("-5")]     // negative quantity
    [InlineData("abc")]    // non-numeric
    [InlineData("")]       // empty
    public void BadQuantity_IsRowError(string quantityText)
    {
        var result = Parse($"SKS,Sky Supply,2026-11-05,{quantityText},2.50,5.00,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Error, row.Status);
        Assert.Contains("quantity", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("xyz")]
    public void BadPrice_IsRowError(string priceText)
    {
        var result = Parse($"SKS,Sky Supply,2026-11-05,100,{priceText},5.00,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Error, row.Status);
        Assert.Contains("price", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NegativeFee_IsRowError()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05,100,2.50,-5.00,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Error, row.Status);
        Assert.Contains("fee", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingSymbol_IsRowError()
    {
        var result = Parse(",Sky Supply,2026-11-05,100,2.50,5.00,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Error, row.Status);
        Assert.Contains("symbol", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ShortRow_IsRowError()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Error, row.Status);
        Assert.Contains("column", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- direction / sells ----------

    [Theory]
    [InlineData("Sell")]
    [InlineData("S")]
    [InlineData("Disposal")]
    [InlineData("Sold")]
    [InlineData("sell out")]
    public void SellRows_AreSkipped(string action)
    {
        var result = Parse($"SKS,Sky Supply,2026-11-05,100,2.50,5.00,{action}");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.SkippedSell, row.Status);
        Assert.Contains("sell", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Buy")]
    [InlineData("B")]
    [InlineData("Acquired")]
    [InlineData("Purchase")]
    [InlineData("buy and hold")]
    public void BuyVariants_AreImported(string action)
    {
        var result = Parse($"SKS,Sky Supply,2026-11-05,100,2.50,5.00,{action}");

        Assert.Equal(ImportRowStatus.Ready, Assert.Single(result.Rows).Status);
    }

    [Fact]
    public void BlankAction_IsTreatedAsBuy()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05,100,2.50,5.00,");

        Assert.Equal(ImportRowStatus.Ready, Assert.Single(result.Rows).Status);
    }

    [Fact]
    public void UnrecognisedAction_IsRowError()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05,100,2.50,5.00,Squanch");

        var row = Assert.Single(result.Rows);
        Assert.Equal(ImportRowStatus.Error, row.Status);
        Assert.Contains("action", row.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SellRow_IsSkippedEvenWithBadOtherFields()
    {
        // Direction check happens before field validation: a sell with a
        // broken price is still reported as a sell skip, not an error.
        var result = Parse("SKS,Sky Supply,2026-11-05,100,garbage,5.00,Sell");

        Assert.Equal(ImportRowStatus.SkippedSell, Assert.Single(result.Rows).Status);
    }

    // ---------- cancelled trades ----------

    [Fact]
    public void CancelledRow_IsSkipped()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy\n" +
                           "SKS,CANCELLED Buy,2026-11-05,100,2.50,0.00,Buy");

        Assert.Equal(ImportRowStatus.SkippedRow, result.Rows[1].Status);
        Assert.Contains("cancel", result.Rows[1].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ImportRowStatus.Ready, result.Rows[0].Status);
    }

    [Fact]
    public void CancelledSellRow_IsSkippedAsCancelNotSell()
    {
        var result = Parse("SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy\n" +
                           "CANCEL Sell order,2026-11-05,100,2.50,0.00,Sell");

        Assert.Equal(ImportRowStatus.SkippedRow, result.Rows[1].Status);
    }

    // ---------- in-file duplicates ----------

    [Fact]
    public void DuplicateInFile_IsMarked()
    {
        var result = Parse(
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy",
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy");

        Assert.Equal(ImportRowStatus.Ready, result.Rows[0].Status);
        Assert.Equal(ImportRowStatus.Duplicate, result.Rows[1].Status);
        Assert.Contains("duplicate", result.Rows[1].Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SameSymbolDifferentDateOrQuantity_IsNotDuplicate()
    {
        var result = Parse(
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy",
            "SKS,Sky Supply,2026-11-06,100,2.50,5.00,Buy",
            "SKS,Sky Supply,2026-11-05,101,2.50,5.00,Buy");

        Assert.All(result.Rows, row => Assert.Equal(ImportRowStatus.Ready, row.Status));
    }

    [Fact]
    public void DuplicateKey_IgnoresPriceAndFee()
    {
        // Same symbol/date/quantity but different price: still a duplicate.
        var result = Parse(
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy",
            "SKS,Sky Supply,2026-11-05,100,9.99,0.00,Buy");

        Assert.Equal(ImportRowStatus.Duplicate, result.Rows[1].Status);
    }

    // ---------- structural edge cases ----------

    [Fact]
    public void BomAndCrlf_AreHandled()
    {
        var csv = "\uFEFFStock Code,Company Name,Trade Date,Units,Price,Brokerage,Action\r\n" +
                  "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy\r\n";

        var result = CommSecCsvParser.Parse(csv);

        Assert.Null(result.Error);
        Assert.Equal(ImportRowStatus.Ready, Assert.Single(result.Rows).Status);
    }

    [Fact]
    public void QuotedFieldsWithCommasAndEscapes_Parse()
    {
        var result = CommSecCsvParser.Parse(
            "Stock Code,Company Name,Trade Date,Units,Price,Brokerage,Action\n" +
            "SKS,\"Sky Supply (Aust), Pty Ltd\",2026-11-05,100,\"2,500.00\",5.00,Buy");

        var row = Assert.Single(result.Rows);
        Assert.Equal("Sky Supply (Aust), Pty Ltd", row.CompanyName);
        Assert.Equal(2500.00m, row.Price);
    }

    [Fact]
    public void QuotedFieldWithEmbeddedQuote_IsUnescaped()
    {
        var result = CommSecCsvParser.Parse(
            "Stock Code,Company Name,Trade Date,Units,Price,Brokerage,Action\n" +
            "SKS,\"The \"\"Big\"\" Co\",2026-11-05,100,2.50,5.00,Buy");

        Assert.Equal("The \"Big\" Co", Assert.Single(result.Rows).CompanyName);
    }

    [Fact]
    public void BlankLines_AreIgnored()
    {
        var result = CommSecCsvParser.Parse(
            "Stock Code,Company Name,Trade Date,Units,Price,Brokerage,Action\n" +
            "\n" +
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy\n" +
            "   \n");

        Assert.Single(result.Rows);
    }

    [Fact]
    public void HeaderOnlyFile_ParsesWithNoRows()
    {
        var result = CommSecCsvParser.Parse(Header + "\n");

        Assert.Null(result.Error);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void EmptyFile_IsError()
    {
        var result = CommSecCsvParser.Parse("");

        Assert.NotNull(result.Error);
        Assert.Contains("empty", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingRequiredColumns_IsError()
    {
        var result = CommSecCsvParser.Parse(
            "Stock Code,Company Name,Brokerage,Action\n" +
            "SKS,Sky Supply,5.00,Buy");

        Assert.NotNull(result.Error);
        Assert.Contains("trade date", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("price", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnrelatedCsv_IsError()
    {
        var result = CommSecCsvParser.Parse("Hello,World\n1,2\n");

        Assert.NotNull(result.Error);
        Assert.Contains("symbol", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- row numbering ----------

    [Fact]
    public void ErrorMessagesUseOneBasedRowNumbers()
    {
        // Row 1 is the header; the bad row is row 3 of the file.
        var result = CommSecCsvParser.Parse(
            Header + "\n" +
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy\n" +
            "SKS,Sky Supply,bad-date,100,2.50,5.00,Buy");

        var errorRow = Assert.Single(result.Rows, row => row.Status == ImportRowStatus.Error);
        Assert.Contains("Row 3", errorRow.Message);
    }

    [Fact]
    public void DataRowsReadMatchesInputCount()
    {
        // No DataRowsRead property on the result; instead assert every data row
        // produced exactly one row entry (ready/skipped/error/duplicate).
        var result = Parse(
            "SKS,Sky Supply,2026-11-05,100,2.50,5.00,Buy",
            "SKS,Sky Supply,2026-11-06,100,2.50,5.00,Sell",
            "SKS,CANCELLED,2026-11-05,100,2.50,5.00,Buy",
            "SKS,Sky Supply,2026-11-07,100,2.50,5.00,Buy");

        Assert.Equal(4, result.Rows.Count);
    }
}
