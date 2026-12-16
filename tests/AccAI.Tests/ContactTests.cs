using AccAI.Core.Entities;
using AccAI.Data.Services;

namespace AccAI.Tests;

public class ContactTests
{
    [Fact]
    public async Task ValidatesIdsAndRejectsDuplicates()
    {
        await using var t = await TestDb.CreateAsync();
        var bad = new Contact { CompanyId = t.Company.Id, Name = "X", Eik = "123", IsCustomer = true, Iban = "BG00XXXX" };
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Contacts.SaveAsync(bad));
        Assert.Contains("Невалиден ЕИК.", ex.Errors);
        Assert.Contains("Невалиден IBAN.", ex.Errors);

        await t.AddContactAsync();
        await Assert.ThrowsAsync<ValidationFailedException>(() => t.AddContactAsync("Друг"));
    }

    [Fact]
    public async Task ForeignEuContactNeedsCountryPrefixedVat()
    {
        await using var t = await TestDb.CreateAsync();
        var c = new Contact { CompanyId = t.Company.Id, Name = "GmbH", Country = "de", VatNumber = "123456789", IsSupplier = true };
        await Assert.ThrowsAsync<ValidationFailedException>(() => t.Contacts.SaveAsync(c));
        c.VatNumber = "DE123456789";
        await t.Contacts.SaveAsync(c);
        Assert.True(c.IsEu);
        Assert.Single(await t.Contacts.SearchAsync(t.Company.Id, "gmb"));
    }
}
