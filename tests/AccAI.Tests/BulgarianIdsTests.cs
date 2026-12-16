using AccAI.Core.Validation;

namespace AccAI.Tests;

public class BulgarianIdsTests
{
    [Theory]
    [InlineData("121684727", true)]   // 9 digits, valid checksum
    [InlineData("831641791", true)]
    [InlineData("121684728", false)]  // wrong check digit
    [InlineData("12168472", false)]   // too short
    [InlineData("12168472A", false)]
    [InlineData("", false)]
    public void Eik(string eik, bool valid) => Assert.Equal(valid, BulgarianIds.IsValidEik(eik));

    [Fact]
    public void Eik13DigitsUsesSecondChecksum()
    {
        // Build a valid 13 digit code from a valid 9 digit base and check that one changed digit breaks it.
        var valid = Enumerable.Range(0, 10).Select(d => "1216847270001"[..12] + d).Single(BulgarianIds.IsValidEik);
        Assert.True(BulgarianIds.IsValidEik(valid));
        Assert.False(BulgarianIds.IsValidEik(valid[..12] + ((valid[12] - '0' + 1) % 10)));
    }

    [Theory]
    [InlineData("7501020018", true)]   // 2 January 1975
    [InlineData("7501020019", false)]  // wrong check digit
    [InlineData("7513020014", false)]  // month 13, checksum ok
    [InlineData("0141010011", true)]   // 1 January 2001
    public void Egn(string egn, bool valid) => Assert.Equal(valid, BulgarianIds.IsValidEgn(egn));

    [Theory]
    [InlineData("BG121684727", true)]
    [InlineData("bg121684727", true)]
    [InlineData("BG7501020018", true)]
    [InlineData("121684727", false)]
    [InlineData("DE121684727", false)]
    public void VatNumber(string vat, bool valid) => Assert.Equal(valid, BulgarianIds.IsValidBulgarianVatNumber(vat));

    [Theory]
    [InlineData("BG80BNBG96611020345678", true)]
    [InlineData("BG80 BNBG 9661 1020 3456 78", true)]
    [InlineData("BG81BNBG96611020345678", false)]
    [InlineData("DE89370400440532013000", true)]
    public void Iban(string iban, bool valid) => Assert.Equal(valid, BulgarianIds.IsValidIban(iban));
}
