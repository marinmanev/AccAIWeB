using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AccAI.Core.Regulatory;
using AccAI.Data.Services;

namespace AccAI.Data.Regulatory;

public sealed class GitHubProposalOptions
{
    /// <summary>owner/repo</summary>
    public string? Repository { get; set; }
    public string BaseBranch { get; set; } = "main";
    /// <summary>A token that may create branches and pull requests. Kept in server configuration, never in the database.</summary>
    public string? Token { get; set; }
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Repository) && !string.IsNullOrWhiteSpace(Token);
}

/// <summary>
/// Puts a logic change proposal (type B) into its own branch with a draft pull request. It never merges, never pushes
/// to the base branch and never deploys: build, tests, diff review and approval by a responsible person happen in the PR.
/// </summary>
public sealed class LogicChangePublisher(HttpClient http, GitHubProposalOptions options)
{
    public async Task<(string Branch, string PullRequestUrl)> PublishAsync(RegulatoryChangeProposal p, RegulatoryDocument doc, CancellationToken ct)
    {
        if (!options.IsConfigured)
            throw new ValidationFailedException(["Публикуването в GitHub не е настроено (Regulatory:GitHub:Repository и Token)."]);
        if (p.Kind != RegulatoryChangeKind.Logic) throw new ValidationFailedException(["Само промени в програмната логика се публикуват като Pull Request."]);
        var api = $"https://api.github.com/repos/{options.Repository}";
        var branch = $"regulatory/proposal-{p.Id}-{DateTime.UtcNow:yyyyMMddHHmmss}";

        var baseRef = await SendAsync<JsonElement>(HttpMethod.Get, $"{api}/git/ref/heads/{options.BaseBranch}", null, ct);
        var sha = baseRef.GetProperty("object").GetProperty("sha").GetString();
        await SendAsync<JsonElement>(HttpMethod.Post, $"{api}/git/refs", new { @ref = $"refs/heads/{branch}", sha }, ct);

        var markdown = Document(p, doc);
        await SendAsync<JsonElement>(HttpMethod.Put, $"{api}/contents/docs/regulatory-proposals/proposal-{p.Id}.md", new
        {
            message = $"Regulatory proposal {p.Id}: {p.Title}",
            content = Convert.ToBase64String(Encoding.UTF8.GetBytes(markdown)),
            branch,
        }, ct);
        var pr = await SendAsync<JsonElement>(HttpMethod.Post, $"{api}/pulls", new
        {
            title = $"[Нормативна промяна] {p.Title}",
            head = branch,
            @base = options.BaseBranch,
            draft = true,
            body = markdown + "\n\n> Създадено автоматично от Regulatory Intelligence Center. Не се слива без build, unit и integration тестове, преглед на diff и одобрение от отговорно лице.",
        }, ct);
        return (branch, pr.GetProperty("html_url").GetString()!);
    }

    public static string Document(RegulatoryChangeProposal p, RegulatoryDocument doc) => $"""
        # Предложение {p.Id}: {p.Title}

        - Източник: {doc.SourceUrl}
        - SHA-256 на оригинала: `{doc.Sha256}`
        - Област: {RegulatoryAreaMap.Label(p.Area)}
        - В сила от: {(p.EffectiveDate is null ? "не е установено" : p.EffectiveDate.Value.ToString("dd.MM.yyyy"))}
        - Засегнати модули: {string.Join(", ", p.AffectedModules.Select(m => RegulatoryAreaMap.Label(m.Module)))}

        {p.TechnicalProposal}
        """;

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
        request.Headers.UserAgent.ParseAdd("AccAIWeB-RegulatoryCenter");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct))!;
    }
}
