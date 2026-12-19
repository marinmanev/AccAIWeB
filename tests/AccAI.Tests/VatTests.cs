using AccAI.Core.Entities;
using AccAI.Core.Vat;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

public class VatTests
{
    private static readonly VatPeriod March = new(2026, 3);
    private static readonly DateOnly Day = new(2026, 3, 10);

    [Fact]
    public async Task LedgersAndReturnFromSalesAndPurchases()
    {
        await using var t = await TestDb.CreateAsync();
        var bg = await t.AddContactAsync();
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");
        await PostAsync(t, Doc(t, DocumentDirection.Sale, bg, (100m, 20), (50m, 9)));
        await PostAsync(t, Doc(t, DocumentDirection.Purchase, supplier, (40m, 20)));

        var data = await new VatService(t.Db).PrepareAsync(t.Company.Id, March);

        var s = Assert.Single(data.Sales);
        Assert.Equal(("01", 1), (s.DocTypeCode, s.Row));
        Assert.Equal("831641791", s.CounterpartyId); // no VAT number: the ЕИК
        Assert.Equal((100m, 20m, 50m, 4.5m, 150m, 24.5m), (s.Base20, s.Vat20, s.Base9, s.Vat9, s.TotalBase, s.TotalVat));
        var p = Assert.Single(data.Purchases);
        Assert.Equal((40m, 8m), (p.BaseFull, p.VatFull));

        var f = data.Figures;
        Assert.Equal((150m, 24.5m, 8m, 16.5m, 0m), (f.F01, f.F20, f.F40, f.F50, f.F60));
        Assert.Equal(16.5m, f.F71);
    }

    [Fact]
    public void VatReturnTotalTaxBaseMatchesSalesLedgerCell02_10Formula()
    {
        var sales = new List<SalesLedgerRow>
        {
            new()
            {
                Base20 = 10m,
                BaseIntraEuAcq = 2m,
                BaseArt82 = 3m,
                Base9 = 4m,
                BaseExport = 5m,
                BaseIntraEuSupply = 6m,
                BaseArt140 = 7m,
                BaseEuServices = 8m,
                BaseDistance = 9m,
                BaseExempt = 10m,
                BaseTriangular = 11m,
            },
        };

        var figures = VatReturnCalculator.Calculate(sales, Array.Empty<PurchaseLedgerRow>());

        // Cell 02-10 = cells 11 + 12 + 13 + 14 + 15 + 16 + 26.
        // Cells 17, 18, 19 and triangular cell 25 are separate and must not inflate total base.
        Assert.Equal(37m, sales[0].TotalBase);
        Assert.Equal(37m, figures.F01);
        Assert.Equal(8m, figures.F17);
        Assert.Equal(9m, figures.F18);
        Assert.Equal(10m, figures.F19);
    }

    [Theory]
    [InlineData(2026, 51130)]
    [InlineData(2027, 60000)]
    [InlineData(2028, 70000)]
    [InlineData(2029, 75000)]
    public void NationalAnnualVatThresholdUsesTheYearSpecificStatutoryAmount(int year, decimal threshold)
    {
        Assert.Equal(threshold, VatTurnoverCalculator.ThresholdForYear(year));
        var overview = VatTurnoverCalculator.Calculate(year, Array.Empty<Document>());
        Assert.Equal(threshold, overview.NationalThreshold);
    }

    [Theory]
    [InlineData(2025)]
    [InlineData(2030)]
    public void AnnualVatThresholdCalculatorRejectsYearsWithoutConfiguredLegalThreshold(int year)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => VatTurnoverCalculator.Calculate(year, Array.Empty<Document>()));
    }

    [Fact]
    public void AnnualVatTurnoverCountsOnlyConfirmedIncludedItemsAndShowsReviewRange()
    {
        static Document Sale(string no, decimal baseAmount, VatTreatment treatment, VatTurnoverOverride mode = VatTurnoverOverride.Automatic) =>
            new()
            {
                Id = int.Parse(no),
                Direction = DocumentDirection.Sale,
                Type = DocumentType.Invoice,
                Status = DocumentStatus.Posted,
                Number = no,
                IssueDate = new DateOnly(2026, 2, 1),
                TaxEventDate = new DateOnly(2026, 2, 1),
                NetAmount = baseAmount,
                VatTreatment = treatment,
                VatTurnoverOverride = mode,
                Lines = [new DocumentLine { VatRate = treatment == VatTreatment.Standard ? 20m : 0m }],
            };

        var docs = new[]
        {
            Sale("1", 30000m, VatTreatment.Standard),
            Sale("2", 12000m, VatTreatment.IntraEuSupply),
            Sale("3", 4000m, VatTreatment.EuServices),
            Sale("4", 7000m, VatTreatment.Exempt),
            Sale("5", 2000m, VatTreatment.DistanceSales),
        };

        var result = VatTurnoverCalculator.Calculate(2026, docs);

        Assert.Equal(42000m, result.IncludedTurnover);
        Assert.Equal(42000m, result.TurnoverLowerBound);
        Assert.Equal(51000m, result.TurnoverUpperBound);
        Assert.Equal(9000m, result.AmountRequiringReview);
        Assert.Equal(2, result.ItemsRequiringReview);
        Assert.False(result.ConfirmedThresholdExceeded);
        Assert.False(result.PossibleThresholdExceeded);
        Assert.Null(result.ApplicationDeadline);
    }

    [Fact]
    public void AnnualVatTurnoverShowsPotentialThresholdCrossingWithoutTreatingReviewAsConfirmed()
    {
        var docs = new[]
        {
            new Document
            {
                Id = 1, Direction = DocumentDirection.Sale, Status = DocumentStatus.Posted,
                Type = DocumentType.Invoice, Number = "1", TaxEventDate = new DateOnly(2026, 6, 10),
                NetAmount = 48000m, VatTreatment = VatTreatment.Standard,
                Lines = [new DocumentLine { VatRate = 20m }],
            },
            new Document
            {
                Id = 2, Direction = DocumentDirection.Sale, Status = DocumentStatus.Posted,
                Type = DocumentType.Invoice, Number = "2", TaxEventDate = new DateOnly(2026, 6, 11),
                NetAmount = 4000m, VatTreatment = VatTreatment.Exempt,
            },
        };

        var result = VatTurnoverCalculator.Calculate(2026, docs);

        Assert.Equal(48000m, result.IncludedTurnover);
        Assert.Equal(48000m, result.TurnoverLowerBound);
        Assert.Equal(52000m, result.TurnoverUpperBound);
        Assert.False(result.ConfirmedThresholdExceeded);
        Assert.True(result.PossibleThresholdExceeded);
        Assert.Equal(new DateOnly(2026, 6, 11), result.PotentialExceedDate);
        Assert.Null(result.RegistrationEffectiveDate);
    }

    [Fact]
    public void AnnualVatTurnoverRecordsConfirmedExceedanceAndSevenDayFilingDeadline()
    {
        var docs = new[]
        {
            new Document
            {
                Id = 1, Direction = DocumentDirection.Sale, Status = DocumentStatus.Posted,
                Type = DocumentType.Invoice, Number = "1", TaxEventDate = new DateOnly(2026, 7, 10),
                NetAmount = 50000m, VatTreatment = VatTreatment.Standard,
                Lines = [new DocumentLine { VatRate = 20m }],
            },
            new Document
            {
                Id = 2, Direction = DocumentDirection.Sale, Status = DocumentStatus.Posted,
                Type = DocumentType.Invoice, Number = "2", TaxEventDate = new DateOnly(2026, 7, 11),
                NetAmount = 2000m, VatTreatment = VatTreatment.IntraEuSupply,
            },
        };

        var result = VatTurnoverCalculator.Calculate(2026, docs);

        Assert.True(result.ConfirmedThresholdExceeded);
        Assert.Equal(new DateOnly(2026, 7, 11), result.ConfirmedExceedDate);
        Assert.Equal(new DateOnly(2026, 7, 12), result.RegistrationEffectiveDate);
        Assert.Equal(new DateOnly(2026, 7, 18), result.ApplicationDeadline);
        Assert.Equal(52000m, result.IncludedTurnover);
        Assert.Equal(870m, result.ConfirmedExcess);
    }

    [Fact]
    public void ManualTurnoverAdjustmentsRequireSeparateEvidenceAndAreCountedByTheirDate()
    {
        var adjustments = new[]
        {
            new VatTurnoverAdjustment
            {
                Id = 1, Date = new DateOnly(2026, 8, 1), Amount = 3000m,
                Description = "Авансово плащане", Decision = VatTurnoverManualDecision.Include,
                LegalBasis = "чл. 168в, ал. 8 ЗДДС", EvidenceReference = "Банково извлечение № 1",
            },
            new VatTurnoverAdjustment
            {
                Id = 2, Date = new DateOnly(2026, 8, 2), Amount = 1500m,
                Description = "Спорна доставка", Decision = VatTurnoverManualDecision.RequiresReview,
            },
            new VatTurnoverAdjustment
            {
                Id = 3, Date = new DateOnly(2026, 8, 3), Amount = 500m,
                Description = "Съпътстваща освободена доставка", Decision = VatTurnoverManualDecision.Exclude,
                LegalBasis = "чл. 168в, ал. 2 ЗДДС", EvidenceReference = "Договор № 7",
            },
        };

        var result = VatTurnoverCalculator.Calculate(2026, Array.Empty<Document>(), adjustments);

        Assert.Equal(3000m, result.IncludedTurnover);
        Assert.Equal(3000m, result.TurnoverLowerBound);
        Assert.Equal(4500m, result.TurnoverUpperBound);
        Assert.Equal(1500m, result.AmountRequiringReview);
        Assert.Equal(1, result.ItemsRequiringReview);
        Assert.Collection(result.Events,
            x => Assert.Equal(1, x.AdjustmentId),
            x => Assert.Equal(2, x.AdjustmentId),
            x => Assert.Equal(3, x.AdjustmentId));
    }

    [Fact]
    public async Task IntraEuSupplyGoesToVies()
    {
        await using var t = await TestDb.CreateAsync();
        var de = await EuContactAsync(t);
        var doc = Doc(t, DocumentDirection.Sale, de, (1000m, 0));
        doc.VatTreatment = VatTreatment.IntraEuSupply;
        doc.VatExemptionReason = "чл. 53, ал. 1 ЗДДС";
        await PostAsync(t, doc);

        var data = await new VatService(t.Db).PrepareAsync(t.Company.Id, March);
        var row = Assert.Single(data.Sales);
        Assert.Equal(1000m, row.BaseIntraEuSupply);
        Assert.Equal("DE123456789", row.CounterpartyId);
        Assert.Equal(1000m, data.Figures.F15);
        var vies = Assert.Single(data.Vies);
        Assert.Equal(("DE123456789", 1000m, 0m), (vies.VatNumber, vies.Goods, vies.Services));
    }

    [Fact]
    public async Task IntraEuAcquisitionIsSelfAssessed()
    {
        await using var t = await TestDb.CreateAsync();
        var de = await EuContactAsync(t);
        var doc = Doc(t, DocumentDirection.Purchase, de, (500m, 20));
        doc.VatTreatment = VatTreatment.IntraEuAcquisition;
        var posted = await PostAsync(t, doc);

        Assert.Equal(500m, posted.TotalAmount); // the supplier is owed the net amount only
        var lines = await t.Db.JournalLines.Include(l => l.Account).Where(l => l.JournalEntryId == posted.JournalEntryId).ToListAsync();
        Assert.Equal(500m, lines.Single(l => l.Account!.Code == "401").Credit);
        Assert.Equal(100m, lines.Single(l => l.Account!.Code == "4531").Debit);
        Assert.Equal(100m, lines.Single(l => l.Account!.Code == "4532").Credit);

        var data = await new VatService(t.Db).PrepareAsync(t.Company.Id, March);
        var protocol = Assert.Single(data.Sales);
        Assert.Equal(("09", 500m, 100m), (protocol.DocTypeCode, protocol.BaseIntraEuAcq, protocol.VatAcqAnd82));
        Assert.Equal((500m, 100m), (data.Purchases[0].BaseFull, data.Purchases[0].VatFull));
        Assert.Equal((500m, 100m, 100m, 0m), (data.Figures.F12, data.Figures.F22, data.Figures.F40, data.Figures.F50));
    }

    [Fact]
    public async Task PurchaseWithoutCreditPutsVatIntoCost()
    {
        await using var t = await TestDb.CreateAsync();
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");
        var doc = Doc(t, DocumentDirection.Purchase, supplier, (100m, 20));
        doc.VatTreatment = VatTreatment.NoCredit;
        var posted = await PostAsync(t, doc);

        var lines = await t.Db.JournalLines.Include(l => l.Account).Where(l => l.JournalEntryId == posted.JournalEntryId).ToListAsync();
        Assert.Equal(120m, lines.Single(l => l.Account!.Code == "602").Debit);
        Assert.DoesNotContain(lines, l => l.Account!.Code == "4531");
        var data = await new VatService(t.Db).PrepareAsync(t.Company.Id, March);
        Assert.Equal(120m, data.Purchases[0].NoCredit);
        Assert.Equal(0m, data.Figures.F40);
    }

    [Fact]
    public async Task CancelledInSamePeriodKeepsZeroRowLaterPeriodGetsNegativeRow()
    {
        await using var t = await TestDb.CreateAsync();
        var bg = await t.AddContactAsync();
        var a = await PostAsync(t, Doc(t, DocumentDirection.Sale, bg, (100m, 20)));
        var b = await PostAsync(t, Doc(t, DocumentDirection.Sale, bg, (30m, 20)));
        await t.Documents.CancelAsync(a.Id, new DateOnly(2026, 3, 20), "грешка");
        await t.Documents.CancelAsync(b.Id, new DateOnly(2026, 4, 2), "грешка");
        var vat = new VatService(t.Db);

        var march = await vat.PrepareAsync(t.Company.Id, March);
        Assert.Equal(2, march.Sales.Count);
        Assert.Equal(0m, march.Sales.Single(r => r.Number == a.Number).TotalBase);
        Assert.Equal(30m, march.Figures.F11);

        var april = await vat.PrepareAsync(t.Company.Id, new VatPeriod(2026, 4));
        var neg = Assert.Single(april.Sales);
        Assert.Equal((-30m, -6m), (neg.Base20, neg.Vat20));
    }

    [Fact]
    public async Task FilingLocksPeriodAndCarriesRefundForward()
    {
        await using var t = await TestDb.CreateAsync();
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");
        var bg = await t.AddContactAsync("Клиент 2", "121684727");
        await PostAsync(t, Doc(t, DocumentDirection.Purchase, supplier, (100m, 20)));
        var vat = new VatService(t.Db);

        var march = await vat.FileAsync(t.Company.Id, March);
        Assert.Equal(20m, march.Refundable);
        var fy = await t.Db.FiscalYears.SingleAsync(y => y.CompanyId == t.Company.Id);
        Assert.Equal(new DateOnly(2026, 3, 31), fy.LockedUntil);
        await Assert.ThrowsAnyAsync<Exception>(() => PostAsync(t, Doc(t, DocumentDirection.Purchase, supplier, (10m, 20), number: "0000009999")));

        var april = Doc(t, DocumentDirection.Sale, bg, (50m, 20));
        april.IssueDate = april.TaxEventDate = new DateOnly(2026, 4, 5);
        await PostAsync(t, april);
        var data = await vat.PrepareAsync(t.Company.Id, new VatPeriod(2026, 4));
        Assert.Equal((10m, 10m, 0m), (data.Figures.F50, data.Figures.F70, data.Figures.F71));
    }

    [Fact]
    public void CreditExpiresAfterThreePeriods()
    {
        var earlier = new[] { (new VatPeriod(2026, 1), 100m, 0m), (new VatPeriod(2026, 2), 0m, 30m) };
        Assert.Equal(70m, VatReturnCalculator.AvailableCredit(earlier, new VatPeriod(2026, 3)));
        Assert.Equal(70m, VatReturnCalculator.AvailableCredit(earlier, new VatPeriod(2026, 4)));
        Assert.Equal(0m, VatReturnCalculator.AvailableCredit(earlier, new VatPeriod(2026, 5)));
    }

    [Fact]
    public async Task NapFilesHaveFixedWidthCp1251Records()
    {
        await using var t = await TestDb.CreateAsync();
        t.Company.Manager = "Иван Петров";
        var bg = await t.AddContactAsync();
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");
        await PostAsync(t, Doc(t, DocumentDirection.Sale, bg, (100m, 20)));
        await PostAsync(t, Doc(t, DocumentDirection.Purchase, supplier, (40m, 20)));
        var data = await new VatService(t.Db).PrepareAsync(t.Company.Id, March);

        var pro = NapFiles.Prodagbi(t.Company, March, data.Sales);
        var pok = NapFiles.Pokupki(t.Company, March, data.Purchases);
        var dek = NapFiles.Deklar(t.Company, March, data.Figures);

        // head 25 + row 15 + type 2 + number 20 + date 10 + id 15 + name 50 + goods 30 = 167, then amounts and a 2 char code.
        Assert.Equal(167 + 17 * 15 + 2 + 2, pro.Length);
        Assert.Equal(167 + 7 * 15 + 2 + 2, pok.Length);
        Assert.Equal(15 + 50 + 6 + 50 + 15 + 15 + 21 * 15 + 4 + 8 * 15 + 2, dek.Length);
        Assert.Equal(new byte[] { 13, 10 }, pro[^2..]);

        var line = NapFiles.Decode(pro);
        Assert.StartsWith("BG121684727    202603   0              1010000000001", line);
        Assert.Equal("10/03/2026", line.Substring(62, 10));
        Assert.Equal("831641791".PadRight(15), line.Substring(72, 15));
        Assert.Equal("Клиент АД".PadRight(50), line.Substring(87, 50));
        Assert.Equal("100.00".PadLeft(15), line.Substring(167, 15));
        Assert.Equal("20.00".PadLeft(15), line.Substring(182, 15));
        Assert.Equal((byte)0xCA, pro[87]); // "К" in Windows-1251
        Assert.Contains("Иван Петров", NapFiles.Decode(dek));
    }

    private static async Task<Contact> EuContactAsync(TestDb t) =>
        await t.Contacts.SaveAsync(new Contact
        {
            CompanyId = t.Company.Id, Name = "Muster GmbH", Country = "DE", VatNumber = "DE123456789",
            IsCustomer = true, IsSupplier = true,
        });

    private static Document Doc(TestDb t, DocumentDirection dir, Contact c, (decimal Price, decimal Rate) first,
        (decimal Price, decimal Rate)? second = null, string? number = null)
    {
        var account = t.Db.Accounts.Single(a => a.CompanyId == t.Company.Id && a.Code == (dir == DocumentDirection.Sale ? "703" : "602"));
        var doc = new Document
        {
            CompanyId = t.Company.Id, Direction = dir, Type = DocumentType.Invoice,
            Number = dir == DocumentDirection.Purchase ? number ?? $"{Random.Shared.Next(1, 999999999):D10}" : "",
            IssueDate = Day, TaxEventDate = Day, ContactId = c.Id,
            VatExemptionReason = first.Rate == 0 ? "чл. 113, ал. 9 ЗДДС" : null,
        };
        foreach (var (price, rate) in new[] { first }.Concat(second is { } s ? new[] { s } : Array.Empty<(decimal, decimal)>()))
            doc.Lines.Add(new DocumentLine
            {
                Description = "Услуга", Quantity = 1, UnitPrice = price, VatRate = rate,
                ReducedVatCategory = rate == 9m ? ReducedVatCategory.BooksAndPeriodicals : ReducedVatCategory.None,
                AccountId = account.Id,
            });
        return doc;
    }

    private static async Task<Document> PostAsync(TestDb t, Document doc)
    {
        await t.Documents.SaveDraftAsync(doc);
        return await t.Documents.PostAsync(doc.Id);
    }

    [Fact]
    public void Partial_credit_coefficient_must_be_between_zero_and_one()
    {
        var sales = Array.Empty<SalesLedgerRow>();
        var purchases = Array.Empty<PurchaseLedgerRow>();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VatReturnCalculator.Calculate(sales, purchases, coefficient: -0.01m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VatReturnCalculator.Calculate(sales, purchases, coefficient: 1.01m));

        // Both legal boundary values remain accepted.
        Assert.Equal(0m, VatReturnCalculator.Calculate(sales, purchases, coefficient: 0m).Coefficient);
        Assert.Equal(1m, VatReturnCalculator.Calculate(sales, purchases, coefficient: 1m).Coefficient);
    }

    [Fact]
    public async Task Invalid_partial_credit_coefficient_does_not_file_or_lock_a_vat_period()
    {
        await using var t = await TestDb.CreateAsync();
        var vat = new VatService(t.Db);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            vat.FileAsync(t.Company.Id, March, coefficient: 1.01m));

        Assert.Empty(await t.Db.VatReturns.ToListAsync());
        var fiscalYear = await t.Db.FiscalYears.SingleAsync(f => f.CompanyId == t.Company.Id);
        Assert.Null(fiscalYear.LockedUntil);
    }

}
