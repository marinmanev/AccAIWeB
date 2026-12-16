namespace AccAI.Core.Entities;

/// <summary>Account classes follow the sections of the Bulgarian national chart of accounts.</summary>
public enum AccountType
{
    /// <summary>Активна сметка: normal debit balance.</summary>
    Active,
    /// <summary>Пасивна сметка: normal credit balance.</summary>
    Passive,
    /// <summary>Активно-пасивна сметка: balance can be on either side (settlement accounts).</summary>
    ActivePassive,
    /// <summary>Задбалансова сметка.</summary>
    OffBalance,
}

public class Account
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    /// <summary>Synthetic code (e.g. 411) or analytical code (e.g. 411.001 or 4531).</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public AccountType Type { get; set; }
    public int? ParentId { get; set; }
    public Account? Parent { get; set; }
    /// <summary>Only leaf accounts take postings; group accounts just sum their children.</summary>
    public bool AllowPosting { get; set; } = true;
    /// <summary>Postings must name a contact (clients, suppliers, accountable persons).</summary>
    public bool RequiresContact { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Section of the chart: the first digit of the code (1 capital ... 7 revenue, 9 off balance).</summary>
    public int Section => Code.Length > 0 && char.IsDigit(Code[0]) ? Code[0] - '0' : 0;

    public override string ToString() => $"{Code} {Name}";
}
