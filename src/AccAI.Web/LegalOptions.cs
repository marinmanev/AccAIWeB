namespace AccAI.Web;

/// <summary>Who runs the service, shown in the terms and the privacy policy. Set under "Legal" in the configuration.</summary>
public sealed class LegalOptions
{
    public string Operator { get; set; } = "операторът на услугата";
    public string Email { get; set; } = "";
    public string Address { get; set; } = "";
    public string Hosting { get; set; } = "доставчика на хостинг";
}
