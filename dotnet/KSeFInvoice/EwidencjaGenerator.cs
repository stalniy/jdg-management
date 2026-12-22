using System.Globalization;

namespace KSeFInvoice;

public sealed class EwidencjaGenerator(
    InvoiceInputService inputService,
    ITransactionDateProvider transactionDateProvider,
    IExchangeRateProvider exchangeRateProvider)
{
    public const int DefaultLookbackMonths = 1;

    private const string ProgrammingServicesNote = "USŁUGI PROGRAMISTYCZNE";
    private const string CurrencyDifferenceNote = "Różnica kursowa";

    public async Task<EwidencjaGenerationResult> GenerateAsync(
        string invoicesRootPath,
        DateOnly month,
        CancellationToken ct = default,
        int lookbackMonths = DefaultLookbackMonths)
    {
        var result = await BuildAsync(invoicesRootPath, month, ct, lookbackMonths);
        string html = EwidencjaHtmlGenerator.Generate(result.Document);
        await InvoicePdfGenerator.GenerateAsync(html, result.OutputPath, new PdfGenerationOptions { Landscape = true });
        return result;
    }

    public async Task<EwidencjaGenerationResult> BuildAsync(
        string invoicesRootPath,
        DateOnly month,
        CancellationToken ct = default,
        int lookbackMonths = DefaultLookbackMonths)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(lookbackMonths);
        DateOnly requestedMonth = new(month.Year, month.Month, 1);
        string monthFolder = Path.Combine(invoicesRootPath, requestedMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture));

        var currentMonthFiles = inputService
            .DiscoverInputFiles(monthFolder)
            .Where(file => file.Format == InvoiceSourceFormat.Yaml)
            .ToList();
        var invoiceFiles = new List<InvoiceInputFile>(currentMonthFiles);
        int availableMonths = (requestedMonth.Year - 1) * 12 + requestedMonth.Month - 1;
        int monthsToCheck = Math.Min(lookbackMonths, availableMonths);

        for (int offset = 1; offset <= monthsToCheck; offset++)
        {
            DateOnly sourceMonth = requestedMonth.AddMonths(-offset);
            string sourceFolder = Path.Combine(invoicesRootPath, sourceMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            invoiceFiles.AddRange(inputService.DiscoverInputFiles(sourceFolder)
                .Where(file => file.Format == InvoiceSourceFormat.Yaml));
        }

        if (invoiceFiles.Count == 0)
            throw new InvalidOperationException($"No YAML invoices found from {requestedMonth.AddMonths(-monthsToCheck):yyyy-MM} through {requestedMonth:yyyy-MM} under '{invoicesRootPath}'.");

        var entries = new List<EwidencjaEntry>();
        var missingCurrencyDifferenceData = new List<string>();

        foreach (var file in invoiceFiles.OrderBy(file => file.InputPath, StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(file.SubmissionPath))
                throw new InvalidOperationException($"Missing KSeF submission sidecar for '{file.InputPath}': expected '{file.SubmissionPath}'.");

            var loadedInvoice = await inputService.LoadAsync(file, ct);
            var submission = await inputService.TryLoadSubmissionAsync(file, ct)
                ?? throw new InvalidOperationException($"Submission sidecar '{file.SubmissionPath}' is empty.");

            string currency = InvoiceMath.GetCurrency(loadedInvoice.InvoiceData);
            DateOnly saleDate = InvoiceMath.ParseDate(InvoiceMath.GetSaleDate(loadedInvoice.InvoiceData), "SaleDate");
            var storedRevenueRate = GetStoredRevenueRate(submission.InvoiceData, currency, saleDate);
            decimal revenueInInvoiceCurrency = InvoiceMath.GetTotals(loadedInvoice.InvoiceData).Net;
            string sourceBaseName = Path.GetFileNameWithoutExtension(file.InputPath);

            if (saleDate.Year == requestedMonth.Year && saleDate.Month == requestedMonth.Month)
            {
                var saleRate = storedRevenueRate ?? await GetExchangeRateAsync(currency, saleDate, ct);
                decimal revenuePln = ConvertRevenueToPln(currency, revenueInInvoiceCurrency, saleRate);

                entries.Add(new EwidencjaEntry
                {
                    EntryDate = saleDate,
                    RevenueDate = saleDate,
                    KsefNumber = submission.KsefNumber ?? string.Empty,
                    AccountingDocumentNumber = loadedInvoice.InvoiceData.InvoiceNumber,
                    ContractorTaxIdentifier = GetContractorTaxIdentifier(loadedInvoice.InvoiceData.Buyer),
                    RyczaltRate = EwidencjaRates.DefaultRevenueRate,
                    RevenuePln = revenuePln,
                    Notes = ProgrammingServicesNote,
                    SourceBaseName = sourceBaseName,
                });
            }

            if (string.Equals(currency, "PLN", StringComparison.OrdinalIgnoreCase))
                continue;

            var confirmationPdfPath = FindConfirmationPdf(file);
            if (confirmationPdfPath == null) {
                Console.WriteLine("Confirmation PDF not found. Skipping course rate difference generation.");
                continue;
            }
            DateOnly transactionDate = await transactionDateProvider.GetTransactionDateAsync(confirmationPdfPath, ct);
            if (transactionDate.Year != requestedMonth.Year || transactionDate.Month != requestedMonth.Month)
                continue;

            var settlementRate = await GetExchangeRateAsync(currency, transactionDate, ct);

            var difference = TryCreateCurrencyDifferenceEntry(
                loadedInvoice.InvoiceData,
                storedRevenueRate,
                sourceBaseName,
                transactionDate,
                settlementRate,
                revenueInInvoiceCurrency,
                missingCurrencyDifferenceData);

            if (difference != null)
                entries.Add(difference);
        }

        entries = entries
            .OrderBy(entry => entry.EntryDate)
            .ThenBy(entry => entry.SourceBaseName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Notes == CurrencyDifferenceNote ? 1 : 0)
            .ToList();

        for (int i = 0; i < entries.Count; i++)
            entries[i].Lp = i + 1;

        var totalsByRate = EwidencjaRates.OrderedRates
            .ToDictionary(rate => rate, rate => RoundPln(entries.Sum(entry => entry.AmountForRate(rate))));

        var document = new EwidencjaDocument
        {
            Month = requestedMonth,
            Entries = entries,
            TotalsByRate = totalsByRate,
            TotalRevenue = RoundPln(entries.Sum(entry => entry.RevenuePln)),
        };

        var currentMonthSourceNames = currentMonthFiles
            .Select(file => Path.GetFileNameWithoutExtension(file.InputPath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string outputBaseName = entries.LastOrDefault(entry => currentMonthSourceNames.Contains(entry.SourceBaseName))?.SourceBaseName
            ?? Path.GetFileNameWithoutExtension(currentMonthFiles.LastOrDefault()?.InputPath)
            ?? requestedMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        string outputPath = Path.Combine(monthFolder, $"{outputBaseName}-ewidencja.pdf");

        return new EwidencjaGenerationResult
        {
            Document = document,
            OutputPath = outputPath,
            MissingCurrencyDifferenceData = missingCurrencyDifferenceData,
        };
    }

    private static InvoiceExchangeRate? GetStoredRevenueRate(InvoiceData submittedInvoice, string currency, DateOnly saleDate)
    {
        var rate = submittedInvoice.ExchangeRate;
        if (rate == null || rate.Rate <= 0m ||
            !string.Equals(rate.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(InvoiceMath.GetCurrency(submittedInvoice), currency, StringComparison.OrdinalIgnoreCase) ||
            InvoiceMath.ParseDate(InvoiceMath.GetSaleDate(submittedInvoice), "SaleDate") != saleDate ||
            !DateOnly.TryParseExact(rate.EffectiveDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveDate) ||
            effectiveDate >= saleDate)
        {
            return null;
        }

        return rate;
    }

    private async Task<InvoiceExchangeRate?> GetExchangeRateAsync(
        string currency,
        DateOnly date,
        CancellationToken ct)
    {
        if (string.Equals(currency, "PLN", StringComparison.OrdinalIgnoreCase))
            return null;

        return await exchangeRateProvider.GetAverageRateForDayBeforeAsync(currency, date, ct);
    }

    private static decimal ConvertRevenueToPln(
        string currency,
        decimal amount,
        InvoiceExchangeRate? settlementRate)
    {
        if (string.Equals(currency, "PLN", StringComparison.OrdinalIgnoreCase))
            return RoundPln(amount);

        if (settlementRate == null)
            throw new InvalidOperationException($"Missing settlement exchange rate for {currency}.");

        return RoundPln(amount * settlementRate.Rate);
    }

    private static EwidencjaEntry? TryCreateCurrencyDifferenceEntry(
        InvoiceData invoiceData,
        InvoiceExchangeRate? revenueRate,
        string sourceBaseName,
        DateOnly transactionDate,
        InvoiceExchangeRate? settlementRate,
        decimal revenueInInvoiceCurrency,
        List<string> missingCurrencyDifferenceData)
    {
        string currency = InvoiceMath.GetCurrency(invoiceData);
        if (string.Equals(currency, "PLN", StringComparison.OrdinalIgnoreCase))
            return null;

        var missing = new List<string>();
        if (revenueRate == null)
            missing.Add("ksef-submission.InvoiceData.ExchangeRate (missing or inapplicable)");
        if (settlementRate == null)
            missing.Add("settlement exchange rate");

        if (missing.Count != 0)
        {
            missingCurrencyDifferenceData.Add($"{sourceBaseName}: {string.Join(", ", missing)}");
            return null;
        }

        decimal invoiceValuePln = RoundPln(revenueInInvoiceCurrency * revenueRate!.Rate);
        decimal settlementValuePln = RoundPln(revenueInInvoiceCurrency * settlementRate!.Rate);
        decimal differencePln = RoundPln(settlementValuePln - invoiceValuePln);

        if (differencePln == 0m)
            return null;

        return new EwidencjaEntry
        {
            EntryDate = transactionDate,
            RevenueDate = transactionDate,
            AccountingDocumentNumber = GetExchangeDifferenceDocumentNumber(invoiceData, transactionDate, currency),
            RyczaltRate = EwidencjaRates.DefaultRevenueRate,
            RevenuePln = differencePln,
            Notes = CurrencyDifferenceNote,
            SourceBaseName = sourceBaseName,
        };
    }

    private static string? FindConfirmationPdf(InvoiceInputFile file)
    {
        string directory = Path.GetDirectoryName(file.InputPath)
            ?? throw new InvalidOperationException($"Cannot determine directory for '{file.InputPath}'.");
        string baseName = Path.GetFileNameWithoutExtension(file.InputPath);
        string shortPrefix = string.Join("-", baseName.Split('-').Take(2));

        var candidates = Directory
            .EnumerateFiles(directory, "*.pdf", SearchOption.TopDirectoryOnly)
            .Where(path =>
            {
                string name = Path.GetFileNameWithoutExtension(path);
                return name.Contains("Potwierdzenie", StringComparison.OrdinalIgnoreCase)
                    && (name.StartsWith(baseName, StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith(shortPrefix, StringComparison.OrdinalIgnoreCase));
            })
            .OrderBy(path => path.Length)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return candidates.Count switch
        {
            0 => null,
            1 => candidates[0],
            _ => throw new InvalidOperationException($"Multiple confirmation PDFs match '{file.InputPath}': {string.Join(", ", candidates)}"),
        };
    }

    private static string GetContractorTaxIdentifier(Party buyer)
    {
        if (!string.IsNullOrWhiteSpace(buyer.Nip))
            return buyer.Nip;

        return buyer.Address.CountryCode ?? string.Empty;
    }

    private static string GetExchangeDifferenceDocumentNumber(
        InvoiceData invoiceData,
        DateOnly transactionDate,
        string currency)
    {
        if (!string.IsNullOrWhiteSpace(invoiceData.Payment?.ExchangeDifferenceDocumentNumber))
            return invoiceData.Payment.ExchangeDifferenceDocumentNumber;

        string invoiceOrdinal = invoiceData.InvoiceNumber
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .ElementAtOrDefault(1)
            ?? transactionDate.Month.ToString("00", CultureInfo.InvariantCulture);

        DateOnly saleDate = InvoiceMath.ParseDate(InvoiceMath.GetSaleDate(invoiceData), "SaleDate");
        if (saleDate.Year != transactionDate.Year || saleDate.Month != transactionDate.Month)
            return $"RKUR/{invoiceOrdinal}/{saleDate:yyyy-MM}/{transactionDate.Year}/{currency}";

        return $"RKUR/{invoiceOrdinal}/{transactionDate.Year}/{currency}";
    }

    private static decimal RoundPln(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
