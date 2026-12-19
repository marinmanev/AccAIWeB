using AccAI.Data.Ai;

namespace AccAI.Web;

/// <summary>The assistant conversation of one browser tab, kept while the user moves between screens of the same company.</summary>
public sealed class AssistantState
{
    public abstract class Item;

    public sealed class Bubble(string text, bool fromUser, bool warning = false, string? footer = null) : Item
    {
        /// <summary>Under an answer: the help sections it used and how long it took.</summary>
        public string? Footer { get; } = footer;
        public string Text { get; } = text;
        public bool FromUser { get; } = fromUser;
        public bool Warning { get; } = warning;
    }

    public sealed class Proposal(EntryProposal entry) : Item
    {
        public EntryProposal Entry { get; } = entry;
        public string? Result { get; set; }
        public bool Done { get; set; }
    }

    public int CompanyId { get; set; }
    public AssistantChat? Chat { get; set; }
    public string? ChatKey { get; set; }
    public List<Item> Items { get; } = [];
    public bool Busy { get; set; }
    public string Status { get; set; } = "";
    public CancellationTokenSource? Cancel { get; set; }
    public TimeSpan? LastElapsed { get; set; }

    public void Reset(int companyId)
    {
        Cancel?.Cancel();
        CompanyId = companyId;
        Chat = null;
        ChatKey = null;
        Items.Clear();
        Busy = false;
        Status = "";
    }
}
