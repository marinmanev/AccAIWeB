namespace AccAI.Core.Validation;

/// <summary>Checksum validation for Bulgarian identifiers.</summary>
public static class BulgarianIds
{
    /// <summary>Validates a 9 or 13 digit ЕИК / Булстат.</summary>
    public static bool IsValidEik(string? eik)
    {
        if (string.IsNullOrWhiteSpace(eik)) return false;
        eik = eik.Trim();
        if (!eik.All(char.IsDigit)) return false;
        if (eik.Length != 9 && eik.Length != 13) return false;

        var d = eik.Select(c => c - '0').ToArray();

        int check9 = Checksum(d, 0, new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, new[] { 3, 4, 5, 6, 7, 8, 9, 10 });
        if (check9 != d[8]) return false;
        if (eik.Length == 9) return true;

        int check13 = Checksum(d, 8, new[] { 2, 7, 3, 5 }, new[] { 4, 9, 5, 7 });
        return check13 == d[12];
    }

    /// <summary>Validates a 10 digit ЕГН, including that it encodes a real date of birth.</summary>
    public static bool IsValidEgn(string? egn)
    {
        if (string.IsNullOrWhiteSpace(egn)) return false;
        egn = egn.Trim();
        if (egn.Length != 10 || !egn.All(char.IsDigit)) return false;

        var d = egn.Select(c => c - '0').ToArray();
        int[] weights = { 2, 4, 8, 5, 10, 9, 7, 3, 6 };
        int sum = 0;
        for (int i = 0; i < 9; i++) sum += d[i] * weights[i];
        int check = sum % 11;
        if (check == 10) check = 0;
        if (check != d[9]) return false;

        int year = d[0] * 10 + d[1];
        int month = d[2] * 10 + d[3];
        int day = d[4] * 10 + d[5];
        if (month > 40) { month -= 40; year += 2000; }
        else if (month > 20) { month -= 20; year += 1800; }
        else year += 1900;

        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);
    }

    /// <summary>Date of birth encoded in a valid ЕГН, or null.</summary>
    public static DateOnly? BirthDateFromEgn(string? egn)
    {
        if (!IsValidEgn(egn)) return null;
        var e = egn!.Trim();
        int year = int.Parse(e[..2]), month = int.Parse(e[2..4]), day = int.Parse(e[4..6]);
        if (month > 40) { month -= 40; year += 2000; }
        else if (month > 20) { month -= 20; year += 1800; }
        else year += 1900;
        return new DateOnly(year, month, day);
    }

    /// <summary>A Bulgarian VAT number is "BG" followed by a valid ЕИК (9 or 13 digits) or ЕГН.</summary>
    public static bool IsValidBulgarianVatNumber(string? vat)
    {
        if (string.IsNullOrWhiteSpace(vat)) return false;
        vat = vat.Trim().ToUpperInvariant();
        if (!vat.StartsWith("BG")) return false;
        var rest = vat[2..];
        return rest.Length == 10 ? IsValidEgn(rest) : IsValidEik(rest);
    }

    /// <summary>Validates an IBAN with the ISO 13616 mod 97 check. Bulgarian IBANs are 22 characters.</summary>
    public static bool IsValidIban(string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban)) return false;
        iban = new string(iban.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        if (iban.Length < 15 || iban.Length > 34 || !iban.All(char.IsLetterOrDigit)) return false;
        if (iban.StartsWith("BG") && iban.Length != 22) return false;

        var rearranged = iban[4..] + iban[..4];
        int remainder = 0;
        foreach (var c in rearranged)
        {
            int value = char.IsDigit(c) ? c - '0' : c - 'A' + 10;
            remainder = value >= 10 ? (remainder * 100 + value) % 97 : (remainder * 10 + value) % 97;
        }
        return remainder == 1;
    }

    private static int Checksum(int[] digits, int offset, int[] weights, int[] fallbackWeights)
    {
        int sum = 0;
        for (int i = 0; i < weights.Length; i++) sum += digits[offset + i] * weights[i];
        int check = sum % 11;
        if (check != 10) return check;

        sum = 0;
        for (int i = 0; i < fallbackWeights.Length; i++) sum += digits[offset + i] * fallbackWeights[i];
        check = sum % 11;
        return check == 10 ? 0 : check;
    }
}
