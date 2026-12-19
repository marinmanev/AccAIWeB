namespace AccAI.Core.Nomenclatures;

public enum NomenclatureDatasetStatus
{
    /// <summary>Shipped but not yet approved here: calculations refuse to use it.</summary>
    PendingApproval,
    /// <summary>Approved by a responsible person (or the verified baseline of this release): may be used.</summary>
    Active,
    Rejected,
}

/// <summary>
/// The approval record of one shipped dataset version (КИД, НКПД, ЗБДОО tables) in this installation. Identified by
/// the SHA-256 of the dataset file, so a changed file is a new record that needs a new approval. Never deleted.
/// </summary>
public class NomenclatureDataset
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public string Version { get; set; } = "";
    public string ResourceName { get; set; } = "";
    public string DatasetSha256 { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public string OriginalSha256 { get; set; } = "";
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public DateOnly ImportedAt { get; set; }
    public int ItemCount { get; set; }
    public NomenclatureDatasetStatus Status { get; set; }
    public DateTime RegisteredAt { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? StatusReason { get; set; }
}
