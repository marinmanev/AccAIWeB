using AccAI.Core.Documents;
using AccAI.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public sealed record StockBalance(int ItemId, string Code, string Name, string Unit, int WarehouseId, string Warehouse, decimal Quantity, decimal Value)
{
    public decimal AverageCost => Quantity == 0 ? 0 : decimal.Round(Value / Quantity, 4);
}

/// <summary>Stock quantities and values with weighted average cost (средно претеглена цена).</summary>
public class InventoryService(AccAIDbContext db)
{
    public static string InventoryAccountCode(ItemKind kind) => kind switch
    {
        ItemKind.Goods => "304",
        ItemKind.Material => "302",
        ItemKind.Product => "303",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Where the cost of stock sold or used goes.</summary>
    public static string CostAccountCode(ItemKind kind) => kind switch
    {
        ItemKind.Goods => "702",
        ItemKind.Product => "701",
        ItemKind.Material => "601",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public Task<List<Item>> ItemsAsync(int companyId) =>
        db.Items.Where(i => i.CompanyId == companyId && i.IsActive).OrderBy(i => i.Code).ToListAsync();

    public async Task<Item> SaveItemAsync(Item item)
    {
        var errors = new List<string>();
        item.Code = item.Code.Trim();
        if (item.Code.Length == 0) errors.Add("Въведете код.");
        if (!Enum.IsDefined(item.Kind)) errors.Add("Невалиден вид артикул.");
        if (string.IsNullOrWhiteSpace(item.Name)) errors.Add("Въведете наименование.");
        if (!DocumentValidator.AllowedVatRates.Contains(item.VatRate)) errors.Add("Невалидна ставка ДДС.");
        if (await db.Items.AnyAsync(i => i.CompanyId == item.CompanyId && i.Code == item.Code && i.Id != item.Id)) errors.Add("Артикул с този код съществува.");
        if (item.Id != 0 && await db.StockMovements.AnyAsync(m => m.ItemId == item.Id) &&
            await db.Items.AsNoTracking().Where(i => i.Id == item.Id).Select(i => i.Kind).SingleAsync() != item.Kind)
            errors.Add("Видът на артикул с наличности не може да се променя.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (item.Id == 0) db.Items.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    public async Task<Warehouse> DefaultWarehouseAsync(int companyId)
    {
        var w = await db.Warehouses.Where(x => x.CompanyId == companyId && x.IsActive).OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (w != null) return w;
        w = new Warehouse { CompanyId = companyId, Name = "Основен склад" };
        db.Warehouses.Add(w);
        await db.SaveChangesAsync();
        return w;
    }

    public Task<List<Warehouse>> WarehousesAsync(int companyId) =>
        db.Warehouses.Where(w => w.CompanyId == companyId && w.IsActive).OrderBy(w => w.Name).ToListAsync();

    public async Task<(decimal Quantity, decimal Value)> BalanceAsync(int itemId, int warehouseId, DateOnly? asOf = null)
    {
        var rows = await db.StockMovements
            .Where(m => m.ItemId == itemId && m.WarehouseId == warehouseId && (asOf == null || m.Date <= asOf))
            .Select(m => new { m.Quantity, m.Value }).ToListAsync();
        return (rows.Sum(r => r.Quantity), rows.Sum(r => r.Value));
    }

    public async Task<List<StockBalance>> BalancesAsync(int companyId, DateOnly asOf, int? warehouseId = null)
    {
        var rows = await db.StockMovements.Include(m => m.Item).Include(m => m.Warehouse)
            .Where(m => m.CompanyId == companyId && m.Date <= asOf && (warehouseId == null || m.WarehouseId == warehouseId))
            .ToListAsync();
        return rows.GroupBy(m => new { m.ItemId, m.WarehouseId })
            .Select(g =>
            {
                var f = g.First();
                return new StockBalance(f.ItemId, f.Item!.Code, f.Item.Name, f.Item.Unit, f.WarehouseId, f.Warehouse!.Name,
                    g.Sum(m => m.Quantity), g.Sum(m => m.Value));
            })
            .Where(b => b.Quantity != 0 || b.Value != 0)
            .OrderBy(b => b.Code).ThenBy(b => b.Warehouse)
            .ToList();
    }

    public Task<List<StockMovement>> MovementsAsync(int itemId, DateOnly from, DateOnly to) =>
        db.StockMovements.Include(m => m.Warehouse)
            .Where(m => m.ItemId == itemId && m.Date >= from && m.Date <= to)
            .OrderBy(m => m.Date).ThenBy(m => m.Id).ToListAsync();

    /// <summary>
    /// Builds the stock movements for a document about to be posted and the extra journal lines for the cost of sales.
    /// Purchases add stock at the line's posted cost; sales take stock out at the current weighted average.
    /// Throws when a sale would take more than the warehouse holds.
    /// </summary>
    public async Task<(List<StockMovement> Movements, List<JournalLine> CostLines)> PlanForDocumentAsync(Document doc, Company company)
    {
        var movements = new List<StockMovement>();
        var costLines = new List<JournalLine>();
        if (doc.Type is DocumentType.DebitNote or DocumentType.Protocol) return (movements, costLines);

        var itemIds = doc.Lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
        if (itemIds.Count == 0) return (movements, costLines);
        var items = await db.Items.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var warehouseId = doc.WarehouseId ?? (await DefaultWarehouseAsync(doc.CompanyId)).Id;
        var accounts = await db.Accounts.Where(a => a.CompanyId == doc.CompanyId).ToDictionaryAsync(a => a.Code);
        var costs = PostingRules.LineCosts(doc, company);
        bool credit = doc.Type == DocumentType.CreditNote;
        var errors = new List<string>();
        var running = new Dictionary<int, (decimal Qty, decimal Value)>();

        for (int i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (line.ItemId is not { } itemId || !items[itemId].IsStocked) continue;
            var item = items[itemId];
            if (!running.TryGetValue(itemId, out var bal)) bal = await BalanceAsync(itemId, warehouseId, doc.TaxEventDate);

            if (doc.Direction == DocumentDirection.Purchase)
            {
                var inventoryAccount = accounts[InventoryAccountCode(item.Kind)];
                if (line.AccountId != inventoryAccount.Id)
                    errors.Add($"Ред {i + 1}: артикул „{item.Name}“ се заприхождава по сметка {inventoryAccount.Code}.");
                var qty = credit ? -line.Quantity : line.Quantity;
                var value = credit ? -costs[i] : costs[i];
                if (credit && bal.Qty + qty < 0) errors.Add($"Ред {i + 1}: недостатъчна наличност от „{item.Name}“ за връщане.");
                movements.Add(Movement(doc, item, warehouseId, credit ? StockMovementKind.PurchaseReturn : StockMovementKind.Receipt, qty, value));
                bal = (bal.Qty + qty, bal.Value + value);
            }
            else
            {
                var avg = bal.Qty > 0 ? bal.Value / bal.Qty : 0;
                decimal qty, value;
                if (credit)
                {
                    qty = line.Quantity;
                    value = DocumentCalculator.Round(avg * qty);
                }
                else
                {
                    qty = -line.Quantity;
                    if (bal.Qty < line.Quantity)
                    {
                        errors.Add($"Ред {i + 1}: наличност от „{item.Name}“ е {bal.Qty:0.###}, продават се {line.Quantity:0.###}.");
                        continue;
                    }
                    // The last unit takes the remaining value so the warehouse never keeps a rounding residue.
                    value = bal.Qty == line.Quantity ? -bal.Value : -DocumentCalculator.Round(avg * line.Quantity);
                }
                movements.Add(Movement(doc, item, warehouseId, credit ? StockMovementKind.SaleReturn : StockMovementKind.Sale, qty, value));
                bal = (bal.Qty + qty, bal.Value + value);

                var amount = Math.Abs(value);
                if (amount != 0)
                {
                    var costAccount = accounts[CostAccountCode(item.Kind)].Id;
                    var stockAccount = accounts[InventoryAccountCode(item.Kind)].Id;
                    costLines.Add(credit
                        ? new JournalLine { AccountId = stockAccount, Debit = amount, Note = item.Name }
                        : new JournalLine { AccountId = costAccount, Debit = amount, Note = item.Name });
                    costLines.Add(credit
                        ? new JournalLine { AccountId = costAccount, Credit = amount, Note = item.Name }
                        : new JournalLine { AccountId = stockAccount, Credit = amount, Note = item.Name });
                }
            }
            running[itemId] = bal;
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        return (movements, costLines);
    }

    /// <summary>Takes materials or goods out of stock for internal use: Dt 601 (or another expense) / Ct 30x.</summary>
    public async Task<StockMovement> IssueAsync(int companyId, int warehouseId, int itemId, decimal quantity, DateOnly date, int expenseAccountId, LedgerService ledger, string note)
    {
        var item = await db.Items.SingleAsync(i => i.Id == itemId && i.CompanyId == companyId);
        var (qty, value) = await BalanceAsync(itemId, warehouseId, date);
        if (quantity <= 0) throw new ValidationFailedException(new[] { "Количеството трябва да е положително." });
        if (qty < quantity) throw new ValidationFailedException(new[] { $"Наличност от „{item.Name}“ е {qty:0.###}." });
        var cost = qty == quantity ? value : DocumentCalculator.Round(value / qty * quantity);

        var stockAccount = await db.Accounts.SingleAsync(a => a.CompanyId == companyId && a.Code == InventoryAccountCode(item.Kind));
        var entry = new JournalEntry
        {
            CompanyId = companyId,
            Date = date,
            Description = $"Изписване {item.Name} {quantity:0.###} {item.Unit}. {note}".Trim(),
            Lines =
            {
                new JournalLine { AccountId = expenseAccountId, Debit = cost },
                new JournalLine { AccountId = stockAccount.Id, Credit = cost },
            },
        };
        await using var tx = await db.Database.BeginTransactionAsync();
        await ledger.PostAsync(entry);
        var m = new StockMovement
        {
            CompanyId = companyId, Date = date, ItemId = itemId, WarehouseId = warehouseId, Kind = StockMovementKind.Issue,
            Quantity = -quantity, UnitCost = DocumentCalculator.Round(cost / quantity), Value = -cost, JournalEntryId = entry.Id, Note = note,
        };
        db.StockMovements.Add(m);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return m;
    }

    /// <summary>Moves stock between warehouses at average cost. No journal entry: the inventory account doesn't change.</summary>
    public async Task TransferAsync(int companyId, int fromWarehouseId, int toWarehouseId, int itemId, decimal quantity, DateOnly date)
    {
        if (fromWarehouseId == toWarehouseId) throw new ValidationFailedException(new[] { "Изберете различни складове." });
        var (qty, value) = await BalanceAsync(itemId, fromWarehouseId, date);
        if (quantity <= 0 || qty < quantity) throw new ValidationFailedException(new[] { $"Наличността е {qty:0.###}." });
        var cost = qty == quantity ? value : DocumentCalculator.Round(value / qty * quantity);
        var unit = DocumentCalculator.Round(cost / quantity);
        db.StockMovements.AddRange(
            new StockMovement { CompanyId = companyId, Date = date, ItemId = itemId, WarehouseId = fromWarehouseId, Kind = StockMovementKind.TransferOut, Quantity = -quantity, UnitCost = unit, Value = -cost },
            new StockMovement { CompanyId = companyId, Date = date, ItemId = itemId, WarehouseId = toWarehouseId, Kind = StockMovementKind.TransferIn, Quantity = quantity, UnitCost = unit, Value = cost });
        await db.SaveChangesAsync();
    }

    /// <summary>Undoes a document's stock movements when it is cancelled.</summary>
    public async Task ReverseDocumentAsync(int documentId, DateOnly date)
    {
        var moves = await db.StockMovements.Where(m => m.DocumentId == documentId).ToListAsync();
        foreach (var m in moves)
            db.StockMovements.Add(new StockMovement
            {
                CompanyId = m.CompanyId, Date = date, ItemId = m.ItemId, WarehouseId = m.WarehouseId, Kind = StockMovementKind.Adjustment,
                Quantity = -m.Quantity, UnitCost = m.UnitCost, Value = -m.Value, DocumentId = documentId, Note = "Анулиране на документ",
            });
        await db.SaveChangesAsync();
    }

    private static StockMovement Movement(Document doc, Item item, int warehouseId, StockMovementKind kind, decimal qty, decimal value) => new()
    {
        CompanyId = doc.CompanyId,
        Date = doc.TaxEventDate,
        ItemId = item.Id,
        WarehouseId = warehouseId,
        Kind = kind,
        Quantity = qty,
        Value = value,
        UnitCost = qty == 0 ? 0 : DocumentCalculator.Round(Math.Abs(value / qty)),
        DocumentId = doc.Id,
    };
}
