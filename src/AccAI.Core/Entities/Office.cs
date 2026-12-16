namespace AccAI.Core.Entities;

/// <summary>
/// An accounting office that signed up on the web: its users and its client companies.
/// Every office's data is walled off from every other office.
/// </summary>
public class Office
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    /// <summary>A disabled office can't sign in. Its data is kept.</summary>
    public bool IsActive { get; set; } = true;
    /// <summary>The office's own Anthropic API key for the AI assistant, encrypted by the web server. Null uses the server's key.</summary>
    public string? AssistantKeyProtected { get; set; }
}
