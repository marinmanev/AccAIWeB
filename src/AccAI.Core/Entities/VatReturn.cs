namespace AccAI.Core.Entities;

/// <summary>A filed VAT return. Filing a period locks its documents and carries a refundable balance forward.</summary>
public class VatReturn
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal Coefficient { get; set; }
    public int SalesCount { get; set; }
    public int PurchaseCount { get; set; }
    public decimal VatCharged { get; set; }   // кл. 20
    public decimal TaxCredit { get; set; }    // кл. 40
    public decimal Payable { get; set; }      // кл. 50
    public decimal Refundable { get; set; }   // кл. 60
    public decimal CreditUsed { get; set; }   // кл. 70
    public decimal ToPay { get; set; }        // кл. 71
    public DateTime FiledAt { get; set; }
}
