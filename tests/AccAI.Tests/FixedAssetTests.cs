using AccAI.Core.Assets;
using AccAI.Core.Entities;
using AccAI.Data.Services;

namespace AccAI.Tests;

public class FixedAssetTests
{
    private static FixedAsset Laptop(int companyId, int accountId) => new()
    {
        CompanyId = companyId, Code = "ДМА-1", Name = "Лаптоп", AssetAccountId = accountId,
        AcquisitionDate = new(2026, 1, 20), InUseDate = new(2026, 1, 20),
        Cost = 2400m, UsefulLifeMonths = 24, TaxCategory = TaxCategory.IV,
    };

    [Fact]
    public void PlanStartsNextMonthAndUsesTaxCategoryRate()
    {
        var plan = DepreciationCalculator.Plan(Laptop(1, 1));
        Assert.Equal((2026, 2), (plan[0].Year, plan[0].Month));
        Assert.Equal(100m, plan[0].Accounting);   // 2400 / 24
        Assert.Equal(100m, plan[0].Tax);          // 2400 * 50% / 12
        Assert.Equal(2400m, plan.Sum(l => l.Accounting));
        Assert.Equal(2400m, plan.Sum(l => l.Tax));
        Assert.Equal(24, plan.Count);
    }

    [Fact]
    public void ElectricCategoryVCarAcquiredFrom2026CanUseUpTo50Percent()
    {
        var car = Laptop(1, 1);
        car.TaxCategory = TaxCategory.V;
        car.IsElectricVehicle = true;
        car.AcquisitionDate = new DateOnly(2026, 1, 1);
        car.Cost = 24000m;

        Assert.Equal(50m, DepreciationCalculator.MaxTaxRate(car));
        Assert.Equal(50m, DepreciationCalculator.TaxRate(car));
        Assert.Equal(1000m, DepreciationCalculator.Plan(car)[0].Tax);
    }

    [Fact]
    public void ElectricCarAcquiredBefore2026RemainsAt25PercentCeiling()
    {
        var car = Laptop(1, 1);
        car.TaxCategory = TaxCategory.V;
        car.IsElectricVehicle = true;
        car.AcquisitionDate = new DateOnly(2025, 12, 31);

        Assert.Equal(25m, DepreciationCalculator.MaxTaxRate(car));
        Assert.Equal(25m, DepreciationCalculator.TaxRate(car));
    }

    [Fact]
    public void NonElectricCategoryVCarRemainsAt25PercentCeiling()
    {
        var car = Laptop(1, 1);
        car.TaxCategory = TaxCategory.V;
        car.IsElectricVehicle = false;
        car.AcquisitionDate = new DateOnly(2026, 1, 1);

        Assert.Equal(25m, DepreciationCalculator.MaxTaxRate(car));
        Assert.Equal(25m, DepreciationCalculator.TaxRate(car));
    }

    [Fact]
    public void ElectricCarRateOverrideCannotExceed50Percent()
    {
        var car = Laptop(1, 1);
        car.TaxCategory = TaxCategory.V;
        car.IsElectricVehicle = true;
        car.AcquisitionDate = new DateOnly(2026, 1, 1);
        car.TaxRateOverride = 75m;

        Assert.Equal(50m, DepreciationCalculator.TaxRate(car));
    }

    [Fact]
    public void RoundingResidueLandsInTheLastMonth()
    {
        var a = Laptop(1, 1);
        a.Cost = 1000m;
        a.UsefulLifeMonths = 36;   // 27.78 a month
        a.TaxCategory = TaxCategory.VII;
        var plan = DepreciationCalculator.Plan(a);
        Assert.Equal(1000m, plan.Sum(l => l.Accounting));
        Assert.Equal(1000m, plan.Sum(l => l.Tax));
        Assert.Equal(36, plan.Count(l => l.Accounting > 0));
        Assert.Equal(27.70m, plan.Where(l => l.Accounting > 0).Last().Accounting);
    }

    [Fact]
    public async Task ElectricVehicleFlagIsOnlyAllowedForCategoryV()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new FixedAssetService(t.Db, t.Ledger);
        var asset = Laptop(t.Company.Id, (await t.Acc("204")).Id);
        asset.IsElectricVehicle = true;
        asset.TaxCategory = TaxCategory.IV;

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveAsync(asset));
        Assert.Contains(error.Errors, x => x.Contains("само за актив от данъчна категория V"));
    }

    [Fact]
    public async Task TaxRateOverrideAboveLegalMaximumIsRejected()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new FixedAssetService(t.Db, t.Ledger);
        var asset = Laptop(t.Company.Id, (await t.Acc("204")).Id);
        asset.TaxCategory = TaxCategory.V;
        asset.IsElectricVehicle = true;
        asset.AcquisitionDate = new DateOnly(2026, 1, 1);
        asset.TaxRateOverride = 51m;

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveAsync(asset));
        Assert.Contains(error.Errors, x => x.Contains("законовия максимум 50%"));
    }

    [Fact]
    public async Task MonthlyRunPostsOnceAndDisposalClearsTheAsset()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new FixedAssetService(t.Db, t.Ledger);
        var a = await svc.SaveAsync(Laptop(t.Company.Id, (await t.Acc("204")).Id));
        var cash = await t.Acc("501");
        var capital = await t.Acc("101");
        await t.Ledger.PostAsync(new JournalEntry
        {
            CompanyId = t.Company.Id, Date = new(2026, 1, 20), Description = "Апорт",
            Lines = { new() { AccountId = (await t.Acc("204")).Id, Debit = 2400 }, new() { AccountId = capital.Id, Credit = 2400 } },
        });

        await svc.RunMonthAsync(t.Company.Id, 2026, 2);
        await svc.RunMonthAsync(t.Company.Id, 2026, 3);
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.RunMonthAsync(t.Company.Id, 2026, 3));

        var reg = (await svc.RegisterAsync(t.Company.Id, new(2026, 3, 31))).Single();
        Assert.Equal(200m, reg.AccumulatedAccounting);
        Assert.Equal(2200m, reg.BookValue);

        await svc.DisposeAsync(a.Id, new(2026, 3, 31), "бракуван");
        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, new(2026, 1, 1), new(2026, 12, 31));
        Assert.Equal(0, tb.Single(r => r.Code == "204").ClosingDebit);
        Assert.Equal(0, tb.Single(r => r.Code == "241").ClosingCredit);
        Assert.Equal(2200m, tb.Single(r => r.Code == "609").ClosingDebit);
        Assert.Equal(200m, tb.Single(r => r.Code == "603").ClosingDebit);
    }

    [Fact]
    public async Task AssetsCannotStartInAlreadyDepreciatedMonths()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new FixedAssetService(t.Db, t.Ledger);
        await svc.RunMonthAsync(t.Company.Id, 2026, 5);
        var late = Laptop(t.Company.Id, (await t.Acc("204")).Id);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveAsync(late));
        Assert.Contains(ex.Errors, e => e.Contains("05.2026"));

        late.OpeningAccumulated = 300m;
        late.OpeningTaxAccumulated = 400m;
        late.OpeningDate = new(2026, 5, 31);
        await svc.SaveAsync(late);
        var plan = DepreciationCalculator.Plan(late);
        Assert.Equal((2026, 6), (plan[0].Year, plan[0].Month));
        Assert.Equal(2100m, plan.Sum(l => l.Accounting));
        Assert.Equal(2000m, plan.Sum(l => l.Tax));
    }
}
