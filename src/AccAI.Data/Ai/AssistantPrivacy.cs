using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AccAI.Core.Validation;

namespace AccAI.Data.Ai;

/// <summary>
/// Removes personal data the model does not need from tool results before they leave the server: ЕГН (also inside a
/// person's ДДС number), IBANs, addresses, e-mails and phone numbers. Amounts, dates, account codes, company names and
/// ЕИК of companies stay, because the answers depend on them.
/// </summary>
public static partial class AssistantPrivacy
{
    public const string EgnMask = "[ЕГН скрито]";

    private static readonly HashSet<string> DropFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "egn", "iban", "address", "email", "phone", "vat_submitter_egn", "personal_id", "post_code",
    };

    /// <summary>Masks a tool result (JSON). Text that is not JSON is masked by pattern.</summary>
    public static string Mask(string toolResult)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(toolResult); }
        catch (JsonException) { return MaskText(toolResult); }
        if (node == null) return toolResult;
        node = MaskNode(node, null);
        return node?.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "null";
    }

    private static JsonNode? MaskNode(JsonNode node, string? name)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (DropFields.Contains(key)) { if (obj[key] is not null) obj[key] = "[скрито]"; continue; }
                    if (obj[key] is JsonValue v) obj[key] = MaskNode(v, key);
                    else if (obj[key] is { } child) MaskNode(child, key);
                }
                return obj;
            case JsonArray arr:
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue v) arr[i] = MaskNode(v, name);
                    else if (arr[i] is { } child) MaskNode(child, name);
                }
                return arr;
            case JsonValue v when v.TryGetValue<string>(out var s):
                // Document numbers are 10 digits too; they are not ЕГН.
                var isDocumentNumber = name is not null && (name.Equals("number", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("_number", StringComparison.OrdinalIgnoreCase)) && !name.Equals("vat_number", StringComparison.OrdinalIgnoreCase);
                return JsonValue.Create(isDocumentNumber ? MaskIban(s) : MaskText(s));
            case JsonValue v:
                return JsonValue.Create(v.GetValue<JsonElement>());
            default:
                return node;
        }
    }

    /// <summary>Masks valid ЕГН (alone or after a country code, as in a person's ДДС number) and IBANs in free text.</summary>
    public static string MaskText(string text) =>
        TenDigits().Replace(MaskIban(text), m => BulgarianIds.IsValidEgn(m.Groups[2].Value) ? m.Groups[1].Value + EgnMask : m.Value);

    private static string MaskIban(string text) =>
        Iban().Replace(text, m => BulgarianIds.IsValidIban(m.Value.Replace(" ", "")) ? m.Value[..2] + "**…" + m.Value.Replace(" ", "")[^4..] : m.Value);


    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){3,7}(?: ?[A-Z0-9]{1,4})?\b")]
    private static partial Regex Iban();

    [GeneratedRegex(@"(?<![\d])((?:[A-Z]{2})?)(\d{10})(?![\d])")]
    private static partial Regex TenDigits();
}
