using System.Text.Json;

namespace AccAI.Data.Ai;

/// <summary>Limits for the server's shared AI account. Zero turns a limit off.</summary>
public sealed record AssistantQuotaLimits
{
    public int MessagesPerOffice { get; init; } = 30;
    public int MessagesTotal { get; init; } = 300;

    /// <summary>Estimated Neurons the whole server may use per UTC day. Keep it under the free 10,000 so nothing is billed.</summary>
    public int NeuronsTotal { get; init; } = 9000;

    /// <summary>Estimated Neurons one office may use per UTC day, so no office uses up the shared quota.</summary>
    public int NeuronsPerOffice { get; init; } = 2000;

    /// <summary>Neurons per million tokens for the model (GLM-4.7-Flash: $0.0605 and $0.40 per M tokens at $0.011 per 1,000 Neurons).</summary>
    public double InputNeuronsPerMillion { get; init; } = 5500;
    public double OutputNeuronsPerMillion { get; init; } = 36364;

    public double Neurons(AssistantTokenUsage u) =>
        u.InputTokens * InputNeuronsPerMillion / 1_000_000 + u.OutputTokens * OutputNeuronsPerMillion / 1_000_000;
}

/// <summary>Today's figures for the status line.</summary>
public sealed record AssistantQuotaStatus(
    int OfficeMessages, int OfficeMessagesLimit, int TotalMessages, int TotalMessagesLimit,
    double OfficeNeurons, int OfficeNeuronsLimit, double TotalNeurons, int TotalNeuronsLimit, bool ProviderQuotaExhausted)
{
    public int OfficeMessagesLeft => OfficeMessagesLimit <= 0 ? int.MaxValue : Math.Max(0, OfficeMessagesLimit - OfficeMessages);
    public int TotalMessagesLeft => TotalMessagesLimit <= 0 ? int.MaxValue : Math.Max(0, TotalMessagesLimit - TotalMessages);

    /// <summary>Messages this office can still send today: the smaller of its own and the server's allowance.</summary>
    public int MessagesLeft => ProviderQuotaExhausted ? 0 : Math.Min(OfficeMessagesLeft, TotalMessagesLeft);

    public double NeuronsLeft => Math.Max(0, Math.Min(
        OfficeNeuronsLimit <= 0 ? double.MaxValue : OfficeNeuronsLimit - OfficeNeurons,
        TotalNeuronsLimit <= 0 ? double.MaxValue : TotalNeuronsLimit - TotalNeurons));
}

/// <summary>
/// Counts the server's AI use per UTC day (the day Cloudflare's free allocation resets): messages and estimated Neurons,
/// per office and in total. Kept in a small JSON file so a restart does not reset the day. Offices that use their own
/// API key are not counted. It never turns on paid use: when a limit is reached, calls stop until the next day.
/// </summary>
public sealed class AssistantQuota
{
    private readonly object _lock = new();
    private readonly TimeProvider _clock;
    private readonly string? _file;
    private State _state;

    public AssistantQuotaLimits Limits { get; }

    public AssistantQuota(AssistantQuotaLimits limits, string? file = null, TimeProvider? clock = null)
    {
        Limits = limits;
        _clock = clock ?? TimeProvider.System;
        _file = file;
        _state = Load() ?? new State { Day = Today };
    }

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);

    public AssistantQuotaStatus StatusFor(int officeId)
    {
        lock (_lock)
        {
            Roll();
            return new AssistantQuotaStatus(
                _state.OfficeMessages.GetValueOrDefault(officeId), Limits.MessagesPerOffice, _state.TotalMessages, Limits.MessagesTotal,
                _state.OfficeNeurons.GetValueOrDefault(officeId), Limits.NeuronsPerOffice, _state.TotalNeurons, Limits.NeuronsTotal,
                _state.ProviderQuotaExhausted);
        }
    }

    /// <summary>Takes one message from today's allowance, or says in Bulgarian why not.</summary>
    public bool TryStartMessage(int officeId, out string? refusal)
    {
        lock (_lock)
        {
            Roll();
            refusal = Refusal(officeId, checkMessages: true);
            if (refusal != null) return false;
            _state.OfficeMessages[officeId] = _state.OfficeMessages.GetValueOrDefault(officeId) + 1;
            _state.TotalMessages++;
            Save();
            return true;
        }
    }

    /// <summary>Checks the Neuron budgets before a model call. Throws when today's budget is used up.</summary>
    public void EnsureCallAllowed(int officeId)
    {
        lock (_lock)
        {
            Roll();
            if (Refusal(officeId, checkMessages: false) is { } refusal)
                throw new AssistantProviderException(refusal) { IsQuotaExhausted = true }; // no status code: the app's own limit, not the service's
        }
    }

    public void Record(int officeId, AssistantTokenUsage usage)
    {
        var neurons = Limits.Neurons(usage);
        lock (_lock)
        {
            Roll();
            _state.OfficeNeurons[officeId] = _state.OfficeNeurons.GetValueOrDefault(officeId) + neurons;
            _state.TotalNeurons += neurons;
            _state.InputTokens += usage.InputTokens;
            _state.OutputTokens += usage.OutputTokens;
            Save();
        }
    }

    /// <summary>Cloudflare said the free daily allocation is used up: stop until the next UTC day.</summary>
    public void MarkProviderQuotaExhausted()
    {
        lock (_lock)
        {
            Roll();
            _state.ProviderQuotaExhausted = true;
            Save();
        }
    }

    /// <summary>A budget for one office's chat, for <see cref="AssistantChatOptions.Budget"/>.</summary>
    public IAssistantBudget BudgetFor(int officeId) => new OfficeBudget(this, officeId);

    private sealed class OfficeBudget(AssistantQuota quota, int officeId) : IAssistantBudget
    {
        public void EnsureAvailable() => quota.EnsureCallAllowed(officeId);
        public void Record(AssistantTokenUsage usage) => quota.Record(officeId, usage);
    }

    private string? Refusal(int officeId, bool checkMessages)
    {
        if (_state.ProviderQuotaExhausted)
            return "Безплатната дневна квота на Cloudflare Workers AI е изчерпана. Асистентът ще работи отново след 00:00 UTC.";
        if (Limits.NeuronsTotal > 0 && _state.TotalNeurons >= Limits.NeuronsTotal)
            return "Общият дневен лимит на асистента за сървъра е достигнат. Асистентът ще работи отново след 00:00 UTC.";
        if (Limits.NeuronsPerOffice > 0 && _state.OfficeNeurons.GetValueOrDefault(officeId) >= Limits.NeuronsPerOffice)
            return "Дневният лимит на офиса за асистента е достигнат. Асистентът ще работи отново след 00:00 UTC.";
        if (!checkMessages) return null;
        if (Limits.MessagesTotal > 0 && _state.TotalMessages >= Limits.MessagesTotal)
            return "Общият дневен лимит на съобщения към асистента за сървъра е достигнат. Опитайте утре.";
        if (Limits.MessagesPerOffice > 0 && _state.OfficeMessages.GetValueOrDefault(officeId) >= Limits.MessagesPerOffice)
            return $"Дневният лимит от {Limits.MessagesPerOffice} съобщения към асистента за офиса е изчерпан. Опитайте утре.";
        return null;
    }

    private void Roll()
    {
        if (_state.Day == Today) return;
        _state = new State { Day = Today };
        Save();
    }

    private State? Load()
    {
        if (_file == null || !File.Exists(_file)) return null;
        try
        {
            var s = JsonSerializer.Deserialize<State>(File.ReadAllText(_file));
            return s?.Day == Today ? s : null;
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    private void Save()
    {
        if (_file == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (IOException) { /* counting goes on in memory */ }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class State
    {
        public DateOnly Day { get; set; }
        public int TotalMessages { get; set; }
        public Dictionary<int, int> OfficeMessages { get; set; } = [];
        public double TotalNeurons { get; set; }
        public Dictionary<int, double> OfficeNeurons { get; set; } = [];
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public bool ProviderQuotaExhausted { get; set; }
    }
}
