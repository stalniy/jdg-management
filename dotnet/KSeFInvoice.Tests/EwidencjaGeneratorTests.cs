using System.Globalization;
using System.Text;
using KSeFInvoice;

namespace KSeFInvoice.Tests;

public sealed class EwidencjaGeneratorTests
{
    [Fact]
    public async Task PlnInvoice_PlacesRevenueInDefaultRyczaltColumn()
    {
        using var fixture = new EwidencjaFixture();
        fixture.AddInvoice("f-01-07-2026", currency: "PLN", unitPrice: 1000m, transactionDate: new DateOnly(2026, 7, 10), includeConfirmation: false);

        var result = await fixture.BuildAsync("2026-07");
        var entry = Assert.Single(result.Document.Entries);

        Assert.Equal(1000m, entry.RevenuePln);
        Assert.Equal(1000m, entry.AmountForRate(12m));
        Assert.Equal(0m, entry.AmountForRate(8.5m));
        Assert.Equal(1000m, result.Document.TotalRevenue);
        Assert.Empty(fixture.ExchangeRateProvider.Calls);
        Assert.Empty(fixture.TransactionDateCalls);
    }

    [Fact]
    public async Task MissingConfirmation_KeepsForeignCurrencyRevenueAndSkipsCurrencyDifference()
    {
        using var fixture = new EwidencjaFixture();
        var saleDate = new DateOnly(2026, 7, 5);
        fixture.ExchangeRateProvider.Set("USD", saleDate, 4m);
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "USD",
            unitPrice: 100m,
            saleDate: "2026-07-05",
            transactionDate: new DateOnly(2026, 7, 10),
            submissionRate: 3.7m,
            includeConfirmation: false);

        var result = await fixture.BuildAsync("2026-07");
        var entry = Assert.Single(result.Document.Entries);

        Assert.Equal("USŁUGI PROGRAMISTYCZNE", entry.Notes);
        Assert.Equal(saleDate, entry.EntryDate);
        Assert.Equal(saleDate, entry.RevenueDate);
        Assert.Equal(370m, entry.RevenuePln);
        Assert.Equal(370m, result.Document.TotalRevenue);
        Assert.Equal(370m, result.Document.TotalsByRate[12m]);
        Assert.Empty(result.MissingCurrencyDifferenceData);
        Assert.Empty(fixture.TransactionDateCalls);
        Assert.Empty(fixture.ExchangeRateProvider.Calls);
    }

    [Fact]
    public async Task MissingConfirmation_ContinuesProcessingInvoicesWithConfirmation()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 5), 4m);
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 4.1m);
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "USD",
            unitPrice: 100m,
            saleDate: "2026-07-05",
            transactionDate: new DateOnly(2026, 7, 10),
            includeConfirmation: false);
        fixture.AddInvoice(
            "f-02-07-2026",
            currency: "USD",
            unitPrice: 200m,
            saleDate: "2026-07-05",
            transactionDate: new DateOnly(2026, 7, 10),
            submissionRate: 4m);

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal(3, result.Document.Entries.Count);
        Assert.Equal(new[] { 1, 2, 3 }, result.Document.Entries.Select(entry => entry.Lp));
        var difference = Assert.Single(result.Document.Entries, entry => entry.Notes == "Różnica kursowa");
        Assert.Equal("f-02-07-2026", difference.SourceBaseName);
        Assert.Equal(20m, difference.RevenuePln);
        Assert.Equal(1220m, result.Document.TotalRevenue);
        Assert.Equal(1220m, result.Document.TotalsByRate[12m]);
        Assert.Empty(result.MissingCurrencyDifferenceData);
        Assert.EndsWith("f-02-07-2026-Potwierdzenie.pdf", Assert.Single(fixture.TransactionDateCalls), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsdInvoice_ConvertsRevenueIntoPln()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 4m);
        fixture.AddInvoice("f-01-07-2026", currency: "USD", unitPrice: 100m, transactionDate: new DateOnly(2026, 7, 10));

        var result = await fixture.BuildAsync("2026-07");
        var entry = Assert.Single(result.Document.Entries);

        Assert.Equal(400m, entry.RevenuePln);
        Assert.Equal(400m, entry.AmountForRate(12m));
    }

    [Fact]
    public async Task SaleDate_DrivesProgrammingServicesRow_AndTransactionDateDrivesCurrencyDifferenceRow()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 9), 4m);
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 4.1m);
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "USD",
            unitPrice: 100m,
            issueDate: "2026-08-05",
            saleDate: "2026-07-09",
            transactionDate: new DateOnly(2026, 7, 10),
            submissionRate: 4m);

        var result = await fixture.BuildAsync("2026-07");
        var serviceEntry = result.Document.Entries.Single(entry => entry.Notes == "USŁUGI PROGRAMISTYCZNE");
        var differenceEntry = result.Document.Entries.Single(entry => entry.Notes == "Różnica kursowa");

        Assert.Equal(new DateOnly(2026, 7, 9), serviceEntry.RevenueDate);
        Assert.Equal(new DateOnly(2026, 7, 9), serviceEntry.EntryDate);
        Assert.Equal(400m, serviceEntry.RevenuePln);
        Assert.Equal(new DateOnly(2026, 7, 10), differenceEntry.RevenueDate);
        Assert.Equal(new DateOnly(2026, 7, 10), differenceEntry.EntryDate);
        Assert.Equal(10m, differenceEntry.RevenuePln);
    }

    [Fact]
    public async Task PositiveCurrencyDifference_CreatesAdditionalEntry()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 5), 3.7m);
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 3.9m);
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "USD",
            unitPrice: 100m,
            saleDate: "2026-07-05",
            transactionDate: new DateOnly(2026, 7, 10),
            submissionRate: 3.7m);

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal(2, result.Document.Entries.Count);
        Assert.Equal(20m, result.Document.Entries[1].RevenuePln);
        Assert.Equal("Różnica kursowa", result.Document.Entries[1].Notes);
        Assert.Equal("RKUR/01/2026/USD", result.Document.Entries[1].AccountingDocumentNumber);
    }

    [Fact]
    public async Task NegativeCurrencyDifference_CreatesNegativeAdditionalEntry()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 5), 3.7m);
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 3.6m);
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "USD",
            unitPrice: 100m,
            saleDate: "2026-07-05",
            transactionDate: new DateOnly(2026, 7, 10),
            submissionRate: 3.7m);

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal(-10m, result.Document.Entries[1].RevenuePln);
        Assert.Equal(-10m, result.Document.Entries[1].AmountForRate(12m));
    }

    [Fact]
    public async Task CustomCurrencyDifferenceDocumentNumber_IsUsedWhenProvided()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 5), 3.7m);
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 3.9m);
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "USD",
            unitPrice: 100m,
            saleDate: "2026-07-05",
            transactionDate: new DateOnly(2026, 7, 10),
            submissionRate: 3.7m,
            exchangeDifferenceDocumentNumber: "RK/OWN/2026");

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal("RK/OWN/2026", result.Document.Entries[1].AccountingDocumentNumber);
    }

    [Fact]
    public async Task MissingSubmissionExchangeRate_RecordsMissingCurrencyDifferenceData()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 3.9m);
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "USD",
            unitPrice: 100m,
            transactionDate: new DateOnly(2026, 7, 10));

        var result = await fixture.BuildAsync("2026-07");

        Assert.Single(result.Document.Entries);
        string missing = Assert.Single(result.MissingCurrencyDifferenceData);
        Assert.Contains("f-01-07-2026", missing, StringComparison.Ordinal);
        Assert.Contains("ksef-submission.InvoiceData.ExchangeRate", missing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingKsefId_LeavesFieldEmpty()
    {
        using var fixture = new EwidencjaFixture();
        fixture.AddInvoice(
            "f-01-07-2026",
            currency: "PLN",
            unitPrice: 100m,
            transactionDate: new DateOnly(2026, 7, 10),
            ksefNumber: null);

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal(string.Empty, Assert.Single(result.Document.Entries).KsefNumber);
    }

    [Fact]
    public async Task MultipleInvoicesInOneMonth_SortAndNumberCorrectly()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 27), 3.8m);
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 3.7m);
        fixture.AddInvoice("f-02-07-2026", currency: "USD", unitPrice: 200m, transactionDate: new DateOnly(2026, 7, 27));
        fixture.AddInvoice("f-01-07-2026", currency: "USD", unitPrice: 100m, transactionDate: new DateOnly(2026, 7, 10));

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal(2, result.Document.Entries.Count);
        Assert.Equal(1, result.Document.Entries[0].Lp);
        Assert.Equal("F/01/07/2026", result.Document.Entries[0].AccountingDocumentNumber);
        Assert.Equal(2, result.Document.Entries[1].Lp);
        Assert.Equal("F/02/07/2026", result.Document.Entries[1].AccountingDocumentNumber);
    }

    [Fact]
    public async Task MonthlyTotals_AreCalculatedAcrossInvoices()
    {
        using var fixture = new EwidencjaFixture();
        fixture.ExchangeRateProvider.Set("USD", new DateOnly(2026, 7, 10), 4m);
        fixture.AddInvoice("f-01-07-2026", currency: "PLN", unitPrice: 100m, transactionDate: new DateOnly(2026, 7, 5));
        fixture.AddInvoice("f-02-07-2026", currency: "USD", unitPrice: 50m, transactionDate: new DateOnly(2026, 7, 10));

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal(300m, result.Document.TotalRevenue);
        Assert.Equal(300m, result.Document.TotalsByRate[12m]);
        Assert.Equal(0m, result.Document.TotalsByRate[17m]);
    }

    [Theory]
    [InlineData("2026-11", "2026-12", "f-01-11-2026", "RKUR/01/2026-11/2026/USD")]
    [InlineData("2026-12", "2027-01", "f-01-12-2026", "RKUR/01/2026-12/2027/USD")]
    public async Task PreviousMonthInvoice_ContributesDifferenceInPaymentMonth(
        string invoiceMonth, string paymentMonth, string baseName, string documentNumber)
    {
        using var fixture = new EwidencjaFixture();
        var saleDate = DateOnly.ParseExact($"{invoiceMonth}-15", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var paymentDate = DateOnly.ParseExact($"{paymentMonth}-10", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        fixture.ExchangeRateProvider.Set("USD", paymentDate, 4.15m);
        fixture.AddInvoice(baseName,
            currency: "USD",
            unitPrice: 10000m,
            transactionDate: paymentDate,
            issueDate: saleDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            saleDate: saleDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            submissionRate: 4.05m,
            folderMonth: invoiceMonth);

        var original = await fixture.BuildAsync(invoiceMonth);
        Assert.Equal(40500m, Assert.Single(original.Document.Entries).RevenuePln);
        Assert.Empty(fixture.ExchangeRateProvider.Calls);

        var result = await fixture.BuildAsync(paymentMonth);
        var entry = Assert.Single(result.Document.Entries);
        Assert.Equal(paymentDate, entry.EntryDate);
        Assert.Equal(paymentDate, entry.RevenueDate);
        Assert.Equal("Różnica kursowa", entry.Notes);
        Assert.Equal(documentNumber, entry.AccountingDocumentNumber);
        Assert.Equal(1000m, entry.RevenuePln);
        Assert.Equal(1000m, result.Document.TotalsByRate[12m]);
        Assert.Equal(("USD", paymentDate), Assert.Single(fixture.ExchangeRateProvider.Calls));
        Assert.Equal($"{paymentMonth}-ewidencja.pdf", Path.GetFileName(result.OutputPath));
        Assert.Equal(paymentMonth, Path.GetFileName(Path.GetDirectoryName(result.OutputPath)));

        var repeated = await fixture.BuildAsync(paymentMonth);
        var repeatedEntry = Assert.Single(repeated.Document.Entries);
        Assert.Equal(entry.AccountingDocumentNumber, repeatedEntry.AccountingDocumentNumber);
        Assert.Equal(entry.RevenuePln, repeatedEntry.RevenuePln);
        Assert.Equal(result.OutputPath, repeated.OutputPath);
    }

    [Fact]
    public async Task LookbackMonths_ControlsWhichOlderInvoicesAreDiscovered()
    {
        using var fixture = new EwidencjaFixture();
        var paymentDate = new DateOnly(2026, 12, 10);
        fixture.ExchangeRateProvider.Set("USD", paymentDate, 4.15m);
        fixture.AddInvoice("f-01-09-2026", "USD", 10000m, paymentDate,
            issueDate: "2026-09-15", saleDate: "2026-09-15", submissionRate: 4.05m, folderMonth: "2026-09");
        fixture.AddInvoice("f-01-11-2026", "USD", 5000m, paymentDate,
            issueDate: "2026-11-15", saleDate: "2026-11-15", submissionRate: 4.05m, folderMonth: "2026-11");
        fixture.AddInvoice("f-01-12-2026", "PLN", 2000m, paymentDate,
            issueDate: "2026-12-15", saleDate: "2026-12-15", folderMonth: "2026-12", includeConfirmation: false);

        var currentOnly = await fixture.BuildAsync("2026-12", lookbackMonths: 0);
        Assert.Equal(2000m, Assert.Single(currentOnly.Document.Entries).RevenuePln);
        Assert.Empty(fixture.TransactionDateCalls);

        var defaultLookup = await fixture.BuildAsync("2026-12");
        Assert.Equal(2, defaultLookup.Document.Entries.Count);
        Assert.Equal(2500m, defaultLookup.Document.TotalRevenue);
        Assert.Equal("f-01-11-2026", defaultLookup.Document.Entries[0].SourceBaseName);
        Assert.Equal("f-01-12-2026-ewidencja.pdf", Path.GetFileName(defaultLookup.OutputPath));
        Assert.EndsWith("f-01-11-2026-Potwierdzenie.pdf", Assert.Single(fixture.TransactionDateCalls), StringComparison.Ordinal);

        var extendedLookup = await fixture.BuildAsync("2026-12", lookbackMonths: 3);
        Assert.Equal(3, extendedLookup.Document.Entries.Count);
        Assert.Equal(3500m, extendedLookup.Document.TotalRevenue);
        Assert.Equal(new[] { "f-01-09-2026", "f-01-11-2026", "f-01-12-2026" },
            extendedLookup.Document.Entries.Select(entry => entry.SourceBaseName));
        Assert.Equal(3, extendedLookup.Document.Entries.Select(entry => entry.AccountingDocumentNumber).Distinct().Count());
    }

    [Fact]
    public async Task PreviousMonthInvoice_WithEarlierPayment_DoesNotContributeToRequestedMonth()
    {
        using var fixture = new EwidencjaFixture();
        fixture.AddInvoice("f-01-11-2026", "USD", 5000m, new DateOnly(2026, 11, 25),
            issueDate: "2026-11-15", saleDate: "2026-11-15", submissionRate: 4.05m, folderMonth: "2026-11");
        fixture.AddInvoice("f-01-12-2026", "PLN", 2000m, new DateOnly(2026, 12, 10),
            issueDate: "2026-12-10", folderMonth: "2026-12", includeConfirmation: false);

        var result = await fixture.BuildAsync("2026-12");

        Assert.Equal(2000m, Assert.Single(result.Document.Entries).RevenuePln);
        Assert.Empty(fixture.ExchangeRateProvider.Calls);
    }

    [Fact]
    public async Task InvalidLookbackMonths_IsRejected()
    {
        using var fixture = new EwidencjaFixture();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.BuildAsync("2026-12", lookbackMonths: -1));
    }

    [Fact]
    public async Task InapplicableSubmissionRate_FallsBackForRevenueAndReportsMissingDifferenceData()
    {
        using var fixture = new EwidencjaFixture();
        var saleDate = new DateOnly(2026, 7, 5);
        var paymentDate = new DateOnly(2026, 7, 10);
        fixture.ExchangeRateProvider.Set("USD", saleDate, 4m);
        fixture.ExchangeRateProvider.Set("USD", paymentDate, 4.1m);
        fixture.AddInvoice("f-01-07-2026", "USD", 100m, paymentDate,
            saleDate: "2026-07-05", submissionRate: 3.7m, submissionRateEffectiveDate: "2026-07-05");

        var result = await fixture.BuildAsync("2026-07");

        Assert.Equal(400m, Assert.Single(result.Document.Entries).RevenuePln);
        Assert.Contains("inapplicable", Assert.Single(result.MissingCurrencyDifferenceData), StringComparison.Ordinal);
        Assert.Equal(new[] { ("USD", saleDate), ("USD", paymentDate) }, fixture.ExchangeRateProvider.Calls);
    }

    private sealed class EwidencjaFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"ksef-ewidencja-tests-{Guid.NewGuid():N}");
        private readonly FakeTransactionDateProvider _transactionDateProvider = new();

        public FakeExchangeRateProvider ExchangeRateProvider { get; } = new();
        public IReadOnlyList<string> TransactionDateCalls => _transactionDateProvider.Calls;

        public void AddInvoice(
            string baseName,
            string currency,
            decimal unitPrice,
            DateOnly transactionDate,
            string issueDate = "2026-08-05",
            string? saleDate = null,
            string? ksefNumber = "123-KSEF",
            decimal? submissionRate = null,
            string? exchangeDifferenceDocumentNumber = null,
            bool includeConfirmation = true,
            string folderMonth = "2026-07",
            string? submissionRateEffectiveDate = null)
        {
            string monthDirectory = Path.Combine(_root, folderMonth);
            Directory.CreateDirectory(monthDirectory);
            string yamlPath = Path.Combine(monthDirectory, $"{baseName}.yaml");
            string confirmationPath = Path.Combine(monthDirectory, $"{baseName}-Potwierdzenie.pdf");
            string submissionPath = Path.Combine(monthDirectory, $"{baseName}.ksef-submission.json");
            string invoiceNumber = InvoiceNumberFromBaseName(baseName);
            string saleDateValue = saleDate ?? transactionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            File.WriteAllText(yamlPath, BuildYaml(invoiceNumber, issueDate, saleDateValue, currency, unitPrice, exchangeDifferenceDocumentNumber));
            File.WriteAllText(submissionPath, BuildSubmissionJson(yamlPath, invoiceNumber, issueDate, saleDateValue, currency, unitPrice, ksefNumber, submissionRate, submissionRateEffectiveDate));
            if (includeConfirmation)
            {
                File.WriteAllText(confirmationPath, "not used by fake provider");
                _transactionDateProvider.Set(confirmationPath, transactionDate);
            }
        }

        public Task<EwidencjaGenerationResult> BuildAsync(string month, int lookbackMonths = EwidencjaGenerator.DefaultLookbackMonths)
        {
            var generator = new EwidencjaGenerator(
                new InvoiceInputService(),
                _transactionDateProvider,
                ExchangeRateProvider);

            return generator.BuildAsync(_root, DateOnly.ParseExact($"{month}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture), lookbackMonths: lookbackMonths);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        private static string BuildYaml(
            string invoiceNumber,
            string issueDate,
            string saleDate,
            string currency,
            decimal unitPrice,
            string? exchangeDifferenceDocumentNumber)
        {
            var paymentExtras = new StringBuilder();
            if (exchangeDifferenceDocumentNumber != null)
                paymentExtras.AppendLine($"  ExchangeDifferenceDocumentNumber: {exchangeDifferenceDocumentNumber}");

            return $$"""
              InvoiceNumber: {{invoiceNumber}}
              IssueDate: {{issueDate}}
              SaleDate: {{saleDate}}
              Currency: {{currency}}
              Seller:
                Nip: 6751818483
                Name: Seller
                Address:
                  Street: Street
                  BuildingNumber: "1"
                  PostalCode: 00-000
                  City: City
              Buyer:
                Name: Overclock Labs, Inc
                Address:
                  Street: Market Street
                  BuildingNumber: "548"
                  PostalCode: "94104"
                  City: San Francisco
                  CountryCode: US
              LineItems:
                - Description: uslugi programistyczne
                  Unit: usl.
                  Quantity: 1
                  UnitPriceNet: {{unitPrice.ToString(CultureInfo.InvariantCulture)}}
                  VatRate: 0
              Payment:
                FormaPlatnosci: 6
                BankAccount: PL123
              {{paymentExtras}}
              """;
        }

        private static string BuildSubmissionJson(
            string yamlPath,
            string invoiceNumber,
            string issueDate,
            string saleDate,
            string currency,
            decimal unitPrice,
            string? ksefNumber,
            decimal? submissionRate,
            string? submissionRateEffectiveDate)
        {
            string effectiveDate = submissionRateEffectiveDate
                ?? DateOnly.ParseExact(saleDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                    .AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string exchangeRateJson = submissionRate == null
                ? "null"
                : $$"""
                  {
                          "Currency": "{{currency}}",
                          "Table": "001/A/NBP/2026",
                          "EffectiveDate": "{{effectiveDate}}",
                          "Rate": {{submissionRate.Value.ToString(CultureInfo.InvariantCulture)}}
                        }
                  """;
            string ksefJson = ksefNumber == null ? "null" : $"\"{ksefNumber}\"";

            return $$"""
              {
                "SourcePath": "{{yamlPath.Replace("\\", "\\\\")}}",
                "SourceFormat": "yaml",
                "ReferenceNumber": "ref",
                "VerificationUrl": "https://example.test",
                "KsefNumber": {{ksefJson}},
                "PollingError": null,
                "SubmittedAtUtc": "2026-08-05T00:00:00Z",
                "InvoiceData": {
                  "InvoiceNumber": "{{invoiceNumber}}",
                  "IssueDate": "{{issueDate}}",
                  "SaleDate": "{{saleDate}}",
                  "Currency": "{{currency}}",
                  "Seller": {
                    "Nip": "6751818483",
                    "Name": "Seller",
                    "Address": {
                      "Street": "Street",
                      "BuildingNumber": "1",
                      "PostalCode": "00-000",
                      "City": "City",
                      "CountryCode": null
                    }
                  },
                  "Buyer": {
                    "Nip": null,
                    "Name": "Overclock Labs, Inc",
                    "Address": {
                      "Street": "Market Street",
                      "BuildingNumber": "548",
                      "PostalCode": "94104",
                      "City": "San Francisco",
                      "CountryCode": "US"
                    }
                  },
                  "LineItems": [
                    {
                      "Description": "uslugi programistyczne",
                      "Unit": "usl.",
                      "Quantity": 1,
                      "UnitPriceNet": {{unitPrice.ToString(CultureInfo.InvariantCulture)}},
                      "VatRate": 0
                    }
                  ],
                  "Payment": {
                    "FormaPlatnosci": 6,
                    "BankAccount": "PL123"
                  },
                  "ExchangeRate": {{exchangeRateJson}}
                }
              }
              """;
        }

        private static string InvoiceNumberFromBaseName(string baseName)
        {
            string[] parts = baseName.Split('-');
            return $"F/{parts[1]}/{parts[2]}/{parts[3]}";
        }
    }

    private sealed class FakeTransactionDateProvider : ITransactionDateProvider
    {
        private readonly Dictionary<string, DateOnly> _dates = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Calls { get; } = [];

        public void Set(string path, DateOnly date) => _dates[path] = date;

        public Task<DateOnly> GetTransactionDateAsync(string pdfPath, CancellationToken ct = default)
        {
            Calls.Add(pdfPath);
            if (!_dates.TryGetValue(pdfPath, out var date))
                throw new InvalidOperationException($"No transaction date fixture for {pdfPath}.");

            return Task.FromResult(date);
        }
    }

    public sealed class FakeExchangeRateProvider : IExchangeRateProvider
    {
        private readonly Dictionary<(string Currency, DateOnly Date), decimal> _rates = [];

        public List<(string Currency, DateOnly Date)> Calls { get; } = [];

        public void Set(string currency, DateOnly date, decimal rate) => _rates[(currency, date)] = rate;

        public Task<InvoiceExchangeRate> GetAverageRateForDayBeforeAsync(string currency, DateOnly date, CancellationToken ct = default)
        {
            Calls.Add((currency, date));
            if (!_rates.TryGetValue((currency, date), out decimal rate))
                throw new InvalidOperationException($"No exchange-rate fixture for {currency} on {date:yyyy-MM-dd}.");

            return Task.FromResult(new InvoiceExchangeRate
            {
                Currency = currency,
                Table = "fixture",
                EffectiveDate = date.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Rate = rate,
            });
        }
    }
}
