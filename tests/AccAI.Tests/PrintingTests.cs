using AccAI.Core.Documents;
using AccAI.Core.Entities;
using AccAI.Printing;

namespace AccAI.Tests;

public class PrintingTests
{
    [Theory]
    [InlineData(0, "нула")]
    [InlineData(1, "едно")]
    [InlineData(12, "дванадесет")]
    [InlineData(20, "двадесет")]
    [InlineData(25, "двадесет и пет")]
    [InlineData(100, "сто")]
    [InlineData(105, "сто и пет")]
    [InlineData(120, "сто и двадесет")]
    [InlineData(121, "сто двадесет и едно")]
    [InlineData(1000, "хиляда")]
    [InlineData(1005, "хиляда и пет")]
    [InlineData(1100, "хиляда и сто")]
    [InlineData(1125, "хиляда сто двадесет и пет")]
    [InlineData(2000, "две хиляди")]
    [InlineData(21000, "двадесет и една хиляди")]
    [InlineData(1000000, "един милион")]
    [InlineData(2350000, "два милиона триста и петдесет хиляди")]
    public void NumberInWords(long n, string words) => Assert.Equal(words, AmountInWords.Number(n));

    [Theory]
    [InlineData("120.50", "Сто и двадесет евро и 50 цента")]
    [InlineData("1.01", "Едно евро и 1 цент")]
    [InlineData("0.99", "Нула евро и 99 цента")]
    public void EuroInWords(string amount, string words) =>
        Assert.Equal(words, AmountInWords.Euro(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void RendersInvoicePdf()
    {
        var doc = SampleInvoice();
        var pdf = InvoicePdf.Render(doc,
            new Company { Name = "Тест ЕООД", Eik = "121684727", VatNumber = "BG121684727", City = "София", Address = "ул. Витоша 1", Manager = "Иван Иванов" },
            new Contact { Name = "Клиент АД", Eik = "831641791", VatNumber = "BG831641791", City = "Пловдив", Address = "бул. Марица 5" },
            new InvoicePdf.Options(IssuedBy: "Мария Петрова"));

        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        var path = Environment.GetEnvironmentVariable("ACCAI_SAMPLE_PDF");
        if (!string.IsNullOrEmpty(path)) File.WriteAllBytes(path, pdf);
    }

    internal static Document SampleInvoice()
    {
        var doc = new Document
        {
            Direction = DocumentDirection.Sale,
            Type = DocumentType.Invoice,
            Number = "0000000042",
            IssueDate = new DateOnly(2026, 12, 15),
            TaxEventDate = new DateOnly(2026, 12, 14),
            DueDate = new DateOnly(2026, 12, 29),
            PaymentMethod = PaymentMethod.BankTransfer,
            Lines =
            {
                new DocumentLine { Description = "Счетоводно обслужване за ноември", Unit = "мес.", Quantity = 1, UnitPrice = 250m, VatRate = 20 },
                new DocumentLine { Description = "Изготвяне на ведомости за заплати", Quantity = 12, UnitPrice = 4.5m, DiscountPercent = 10, VatRate = 20 },
            },
        };
        DocumentCalculator.Recalculate(doc);
        return doc;
    }
}
