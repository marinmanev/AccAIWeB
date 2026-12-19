using System.Globalization;
using AccAI.Data.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace AccAI.Web.Components;

/// <summary>Base for every screen: the session, error display, file downloads and number formats.</summary>
public abstract class AppPage : ComponentBase, IDisposable
{
    public static readonly CultureInfo Bg = CultureInfo.GetCultureInfo("bg-BG");

    [Inject] protected AppSession S { get; set; } = default!;
    [Inject] protected IJSRuntime Js { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected ILogger<AppPage> Log { get; set; } = default!;

    /// <summary>Errors from the last action, shown by &lt;Errors&gt;.</summary>
    protected List<string> ErrorList { get; } = [];
    /// <summary>A short confirmation of the last action.</summary>
    protected string? Notice { get; set; }
    protected bool Busy { get; set; }

    protected override async Task OnInitializedAsync()
    {
        S.Changed += OnSessionChanged;
        if (!await S.EnsureLoadedAsync()) return;
        if (S.Company != null || !NeedsCompany) await LoadAsync();
    }

    /// <summary>Screens that work on the open company wait for one.</summary>
    protected virtual bool NeedsCompany => true;

    /// <summary>Loads the screen's data. Runs at start and whenever another company is opened.</summary>
    protected virtual Task LoadAsync() => Task.CompletedTask;

    private void OnSessionChanged() => InvokeAsync(async () =>
    {
        ErrorList.Clear();
        Notice = null;
        if (S.Company != null || !NeedsCompany) await LoadAsync();
        StateHasChanged();
    });

    /// <summary>Runs an action, turning refused saves into messages instead of a broken page.</summary>
    /// <param name="exclusive">
    /// While an exclusive action runs, a second one on the same screen is refused (returns false and changes nothing):
    /// a double tap on a phone, or a tap that arrives before the button is shown disabled, must not save, post or pay
    /// twice. Pure reads that may overlap an action pass false.
    /// </param>
    protected async Task<bool> TryAsync(Func<Task> action, string? notice = null, bool exclusive = true)
    {
        if (exclusive && _exclusiveRunning) return false;
        if (exclusive) _exclusiveRunning = true;
        ErrorList.Clear();
        Notice = null;
        Busy = true;
        try
        {
            await action();
            Notice = notice;
            return true;
        }
        catch (ValidationFailedException e) { ErrorList.AddRange(e.Errors); }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or System.Xml.XmlException or IOException)
        {
            Log.LogWarning(e, "Action failed");
            ErrorList.Add(e.Message);
        }
        finally
        {
            Busy = false;
            if (exclusive) _exclusiveRunning = false;
        }
        return false;
    }

    private bool _exclusiveRunning;

    protected async Task DownloadAsync(string fileName, byte[] content, string contentType = "application/octet-stream")
    {
        using var stream = new MemoryStream(content);
        using var streamRef = new DotNetStreamReference(stream);
        await Js.InvokeVoidAsync("accai.download", fileName, contentType, streamRef);
    }

    protected Task<bool> ConfirmAsync(string text) => Js.InvokeAsync<bool>("confirm", text).AsTask();

    public static string Money(decimal v) => v.ToString("#,##0.00", Bg);
    public static string Money(decimal? v) => v is decimal d ? Money(d) : "";
    public static string Qty(decimal v) => v.ToString("#,##0.###", Bg);
    public static string Date(DateOnly d) => d.ToString("dd.MM.yyyy", Bg);
    public static string Date(DateOnly? d) => d is DateOnly x ? Date(x) : "";
    public static string SafeFileName(string s) => string.Concat(s.Split(Path.GetInvalidFileNameChars())).Trim();

    public virtual void Dispose()
    {
        S.Changed -= OnSessionChanged;
        GC.SuppressFinalize(this);
    }
}
