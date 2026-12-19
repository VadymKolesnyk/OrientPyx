using System.Text;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Iof;

/// <summary>
/// The <c>Organisation/Id</c> of a club or region, which have no id of their own here. MeOS imports a runner's club from a
/// start or result list only when the organisation has an id (without one the runner comes in clubless). The id is the
/// FNV-1a hash of the type and the name's text key, so a club keeps it in every file, on every computer and after a
/// restart; eight digits, below 2^28, which MeOS takes as the club's own number. Two names with one id cost nothing there:
/// MeOS finds a club whose id is taken under another name by its name.
/// </summary>
internal static class IofOrganisationIds
{
    public static int Of(IofOrganisationType type, string name)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes($"{type}|{TextKey.Of(name)}"))
        {
            hash ^= b;
            hash *= 16777619u;
        }
        return 10_000_000 + (int)(hash % 90_000_000u);
    }
}
