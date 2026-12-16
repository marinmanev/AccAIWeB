namespace AccAI.Core.Entities;

public enum ItemKind
{
    /// <summary>Стоки, account 304. Sales cost: Dt 702 / Ct 304.</summary>
    Goods,
    /// <summary>Материали, account 302. Issued to expenses: Dt 601 / Ct 302.</summary>
    Material,
    /// <summary>Продукция, account 303. Sales cost: Dt 701 / Ct 303.</summary>
    Product,
    /// <summary>A service: appears on invoices but has no stock.</summary>
    Service,
}

public class Item
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "бр.";
    public ItemKind Kind { get; set; } = ItemKind.Goods;
    public string? Barcode { get; set; }
    public decimal SalesPrice { get; set; }
    public decimal VatRate { get; set; } = 20;
    public bool IsActive { get; set; } = true;

    public bool IsStocked => Kind != ItemKind.Service;
    public override string ToString() => $"{Code} {Name}";
}

public class Warehouse
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public override string ToString() => Name;
}

public enum StockMovementKind { Receipt, Issue, Sale, SaleReturn, PurchaseReturn, TransferIn, TransferOut, Adjustment }

/// <summary>A change in quantity of one item in one warehouse. Quantity is positive for stock in and negative for stock out.</summary>
public class StockMovement
{
    public long Id { get; set; }
    public int CompanyId { get; set; }
    public DateOnly Date { get; set; }
    public int ItemId { get; set; }
    public Item? Item { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public StockMovementKind Kind { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Cost per unit: the purchase price for receipts, the weighted average at the time for issues.</summary>
    public decimal UnitCost { get; set; }
    /// <summary>Signed value posted to the inventory account.</summary>
    public decimal Value { get; set; }
    public int? DocumentId { get; set; }
    public int? JournalEntryId { get; set; }
    public string? Note { get; set; }
}
