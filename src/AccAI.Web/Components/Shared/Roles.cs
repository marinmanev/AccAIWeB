using AccAI.Core.Entities;

namespace AccAI.Web.Components.Shared;

public static class Roles
{
    public static readonly (UserRole Value, string Text)[] All =
    [
        (UserRole.Admin, "Администратор (всичко, включително потребители и архив)"),
        (UserRole.Accountant, "Счетоводител (въвежда и осчетоводява)"),
        (UserRole.Viewer, "Само преглед"),
    ];

    public static string Short(UserRole role) => All.First(r => r.Value == role).Text.Split(' ')[0];
}
