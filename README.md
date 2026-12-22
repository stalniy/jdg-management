# JDG management

## Requirements

Requires dotnet Core >= 10

## Submit invoices to KSeF

Place invoice input files under subfolders inside `invoices/`.

Accepted input formats:

- `.xml` as a ready-to-submit KSeF invoice (can be downloaded from https://www.fakturowo.pl/)
- `.yaml` / `.yml` shaped like `InvoiceData` from `dotnet/KSeFInvoice/Program.cs`

Example layout:

```text
invoices/
  2026-04/
    f-01-04-2026.yaml
    f-02-04-2026.xml
```

Each input file maps to files with the same basename in the same folder:

- `f-01-04-2026.pdf`
- `f-01-04-2026.ksef-submission.json`

Behavior:

- if the PDF already exists, the invoice is treated as processed and is skipped
- if the submission sidecar exists but the PDF is missing, the PDF is regenerated without re-submitting to KSeF
- XML and YAML invoices in foreign currency fetch the NBP exchange rate automatically using `P_6` / `SaleDate` minus 1 day, falling back to earlier days only when NBP has no published rate for that date

Minimal YAML example:

```yaml
InvoiceNumber: F/01/04/2026
IssueDate: 2026-04-30
SaleDate: 2026-04-14
Currency: USD
PlaceOfIssue: City
Seller:
  Nip: 1234567890
  Name: John Doe
  Address:
    Street: XXX
    BuildingNumber: XX / XX
    PostalCode: XX-XXX
    City: XXX
Buyer:
  Name: Company, Inc
  Address:
    Street: Some Street
    BuildingNumber: "123"
    PostalCode: "12345"
    City: Client City
    CountryCode: US
LineItems:
  - Description: usługi programistycznie
    Unit: usł.
    Quantity: 1
    UnitPriceNet: 1000
    VatRate: 0
VatExemptionClause: art. 113 ust. 1i9 ustawy o VAT
Notes: odwrotne obciąźenie, reverse charge
Payment:
  FormaPlatnosci: 6
  BankAccount: PLXXX
```

Run:

```bash
dotnet run --project dotnet/KSeFInvoice/KSeFInvoice.csproj
```

The app submits only invoices that do not already have an output PDF or submission sidecar.

## Generate ewidencja przychodów

Generate a monthly printable ewidencja PDF from YAML invoices, KSeF submission sidecars, and matching confirmation PDFs:

```bash
dotnet run --project dotnet/KSeFInvoice/KSeFInvoice.csproj -- ewidencja --month 2026-07
```

By default, the command searches the requested invoice month and the preceding month. Only revenue with a sale date in the requested month and currency differences with a payment date in that month are included. Missing month directories are skipped, so a month can contain only currency differences from earlier invoices.

Use `--lookback-months 0` to search only the requested month, or increase the lookback for older unpaid invoices. For example, `--month 2026-12 --lookback-months 3` searches September through December 2026.

For each invoice in `invoices/yyyy-MM`, the command expects:

- `{invoice}.yaml`
- `{invoice}.ksef-submission.json`
- optionally, a matching `*Potwierdzenie*.pdf` for currency difference entries

Invoice service rows use YAML `SaleDate` for both `Data wpisu` and `Data uzyskania przychodu`. Foreign-currency service revenue reuses the NBP rate stored in the KSeF submission when it matches the invoice currency and sale date, with an NBP lookup as fallback. The PDF text layer is parsed for `Data transakcji` only to generate `Różnica kursowa` rows.

If the confirmation PDF is missing, the invoice service row is still included and currency difference entries are skipped. PLN invoices do not require a confirmation PDF.

For foreign-currency invoices, `Różnica kursowa` rows are calculated automatically from:

- the invoice amount in YAML
- `Data transakcji` from the confirmation PDF
- the NBP average rate from the last published working day preceding `Data transakcji`
- the exchange rate stored in `{invoice}.ksef-submission.json`

The RKUR document number is generated from the invoice number by default. For payments in a different month, the original revenue month is included, for example `RKUR/01/2026-11/2026/USD` for a November invoice paid in December 2026. Override it in YAML when you need to match an accountant-provided sequence:

```yaml
Payment:
  FormaPlatnosci: 6
  BankAccount: PLXXX
  ExchangeDifferenceDocumentNumber: RKUR/9/2026/USD
```

## Test env

Run the test suite with restore enabled, especially from a clean checkout:

```bash
dotnet test dotnet/KSeFInvoice.Tests/KSeFInvoice.Tests.csproj
```

Use `--no-restore` only after the test project has already been restored; otherwise .NET may only build the project without invoking the test runner.

to switch to TEST env, just update `KSEF_ENV` in launchSettings.json to `TEST`

## HOW to

To download DRA:
1. Open e-ZUS and login
2. Go to e-Płatnik tab > Dokumenty wysłane

To download UPP for DRA:
1. Go to DRA (follow instruction above)
2. Select DRA and click on Podgląd poświadczenia przedłożenia > Drukuj

Create new DRA:
1. Open e-Płatnik > Kreatory > Obsługa rozliczenia > Dalej
2. Nowy komplet rozliczeniowy na podstawie danych z poprzedniego miesiąca
3. For preferencyjny ZUS, fill **Podstawa wymiaru składki na ubezpieczenie wypadkowe** with the same **base amount** as **Podstawa wymiaru składek na ubezpieczenia emerytalne i rentowe**. For a full month in 2026 at the minimum preferential base, enter **1441,80 zł** ([ZUS rates for 2026](https://www.zus.pl/baza-wiedzy/skladki-wskazniki-odsetki/skladki/wysokosc-skladek-na-ubezpieczenia-spoleczne)). If you declare a higher base or your base is reduced for a partial month, copy the applicable emerytalne/rentowe base for that month. This field takes the base, not the calculated contribution (e.g. **24,08 zł** at a 1.67% accident insurance rate).
4. Oblicz
5. Fundusz Pracy > Anuluj
6. Wylicz > Weryfikuj (verification status - Brak is ok)
7. Podgląd > Wyślij i zakończ

Calculate fee:
fee = 0.12 * (income - społeczne - 0.5 * zdrowotne)
