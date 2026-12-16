namespace AccAI.Core.Entities;

public enum UserRole
{
    /// <summary>Manages users, companies and settings.</summary>
    Admin,
    /// <summary>Books documents and entries.</summary>
    Accountant,
    /// <summary>Read only access to books and reports.</summary>
    Viewer,
}

public class User
{
    public int Id { get; set; }
    /// <summary>The office the user belongs to. Null only in databases without offices (tests, tools).</summary>
    public int? OfficeId { get; set; }
    /// <summary>On the web the user name is the e-mail address, unique across all offices.</summary>
    public string UserName { get; set; } = "";
    public string FullName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Accountant;
    public bool IsActive { get; set; } = true;
    /// <summary>Set for the default administrator and after a password reset: a new password is asked at sign-in.</summary>
    public bool MustChangePassword { get; set; }
}

public class AuditEntry
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; }
    public int? OfficeId { get; set; }
    public string UserName { get; set; } = "";
    public int? CompanyId { get; set; }
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    /// <summary>Added, Modified or Deleted.</summary>
    public string Action { get; set; } = "";
    /// <summary>JSON with changed property values.</summary>
    public string Changes { get; set; } = "";
}
