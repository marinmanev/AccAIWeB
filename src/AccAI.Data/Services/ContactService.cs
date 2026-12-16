using AccAI.Core.Entities;
using AccAI.Core.Validation;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public class ContactService(AccAIDbContext db)
{
    public Task<List<Contact>> SearchAsync(int companyId, string? text = null)
    {
        var q = db.Contacts.Where(c => c.CompanyId == companyId && c.IsActive);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var t = text.Trim();
            var lower = t.ToLower();
            // ToLower on both sides: LIKE ignores case in SQLite but not in PostgreSQL.
            q = q.Where(c => c.Name.ToLower().Contains(lower) || c.Eik == t || c.VatNumber == t);
        }
        return q.OrderBy(c => c.Name).ToListAsync();
    }

    public async Task<Contact> SaveAsync(Contact contact)
    {
        Normalize(contact);
        var errors = Validate(contact);
        if (!string.IsNullOrEmpty(contact.Eik) &&
            await db.Contacts.AnyAsync(c => c.CompanyId == contact.CompanyId && c.Eik == contact.Eik && c.Id != contact.Id))
            errors.Add("Контрагент с този ЕИК вече съществува.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (contact.Id == 0) db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return contact;
    }

    public static List<string> Validate(Contact c)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(c.Name)) errors.Add("Въведете име.");
        if (!c.IsCustomer && !c.IsSupplier) errors.Add("Отбележете дали е клиент, доставчик или и двете.");

        if (c.Country == "BG" && !string.IsNullOrEmpty(c.Eik))
        {
            bool ok = c.IsPerson ? BulgarianIds.IsValidEgn(c.Eik) : BulgarianIds.IsValidEik(c.Eik);
            if (!ok) errors.Add(c.IsPerson ? "Невалидно ЕГН." : "Невалиден ЕИК.");
        }
        if (c.Country == "BG" && !c.IsPerson && string.IsNullOrEmpty(c.Eik)) errors.Add("Въведете ЕИК.");

        if (!string.IsNullOrEmpty(c.VatNumber))
        {
            if (c.Country == "BG" && !BulgarianIds.IsValidBulgarianVatNumber(c.VatNumber)) errors.Add("Невалиден ДДС номер.");
            if (c.Country != "BG" && !c.VatNumber.StartsWith(c.Country == "GR" ? "EL" : c.Country))
                errors.Add("ДДС номерът трябва да започва с кода на държавата.");
        }
        if (!string.IsNullOrEmpty(c.Iban) && !BulgarianIds.IsValidIban(c.Iban)) errors.Add("Невалиден IBAN.");
        return errors;
    }

    private static void Normalize(Contact c)
    {
        c.Name = c.Name.Trim();
        c.Country = c.Country.Trim().ToUpperInvariant();
        c.Eik = string.IsNullOrWhiteSpace(c.Eik) ? null : c.Eik.Trim();
        c.VatNumber = string.IsNullOrWhiteSpace(c.VatNumber) ? null : c.VatNumber.Replace(" ", "").ToUpperInvariant();
        c.Iban = string.IsNullOrWhiteSpace(c.Iban) ? null : c.Iban.Replace(" ", "").ToUpperInvariant();
    }
}
