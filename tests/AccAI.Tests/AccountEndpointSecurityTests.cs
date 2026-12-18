using AccAI.Web;

namespace AccAI.Tests;

public class AccountEndpointSecurityTests
{
    [Theory]
    [InlineData("/", "/")]
    [InlineData("/companies", "/companies")]
    [InlineData("/account/login", "/")]
    [InlineData("//attacker.example", "/")]
    [InlineData("/\\attacker.example", "/")]
    [InlineData("https://attacker.example", "/")]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    public void Safe_return_allows_only_local_non_account_paths(string? candidate, string expected)
    {
        var method = typeof(AccountEndpoints).GetMethod(
            "SafeReturn",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        Assert.NotNull(method);
        Assert.Equal(expected, method!.Invoke(null, [candidate]));
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("http://example.com")]
    [InlineData("person@example.com")]
    [InlineData("person@example")]
    [InlineData("")]
    [InlineData("a".PadRight(255, 'a') + "@example.com")]
    public void Rejects_invalid_email_addresses(string email)
    {
        Assert.False(AccAI.Data.Services.OfficeService.IsEmail(email));
    }

    [Theory]
    [InlineData("person@example.com")]
    [InlineData("maria.petkova@accounting.bg")]
    public void Accepts_reasonable_email_addresses(string email)
    {
        Assert.True(AccAI.Data.Services.OfficeService.IsEmail(email));
    }
}
