using AccAI.Core.Entities;
using AccAI.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AccAI.Tests;

public class OfficeFilterCoverageTests
{
    [Fact]
    public void Every_company_owned_entity_has_an_office_query_filter()
    {
        using var t = TestDb.CreateEmpty();

        var companyOwned = t.Db.Model.GetEntityTypes()
            .Where(e => e.FindProperty("CompanyId")?.ClrType == typeof(int))
            .ToList();

        Assert.NotEmpty(companyOwned);
        foreach (var entity in companyOwned)
            Assert.NotNull(entity.GetQueryFilter());
    }

    [Fact]
    public void Every_child_entity_has_a_parent_scoped_office_query_filter()
    {
        using var t = TestDb.CreateEmpty();

        var childEntities = new[]
        {
            typeof(JournalLine),
            typeof(DocumentLine),
            typeof(PaymentAllocation),
            typeof(Payslip),
            typeof(Absence),
        };

        foreach (var clrType in childEntities)
        {
            var entity = t.Db.Model.FindEntityType(clrType);
            Assert.NotNull(entity);
            Assert.NotNull(entity!.GetQueryFilter());
        }
    }

    [Fact]
    public void Office_company_user_and_audit_entities_are_scoped()
    {
        using var t = TestDb.CreateEmpty();

        var scopedEntities = new[]
        {
            typeof(Office),
            typeof(Company),
            typeof(User),
            typeof(AuditEntry),
        };

        foreach (var clrType in scopedEntities)
        {
            var entity = t.Db.Model.FindEntityType(clrType);
            Assert.NotNull(entity);
            Assert.NotNull(entity!.GetQueryFilter());
        }
    }
}
