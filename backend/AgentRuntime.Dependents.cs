using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

/// <summary>MEN-17 (docs/agent-menores.md): the children linked to this contact from the CRM are read only to keep their prescriptions closed.
/// The conversation never offers, chooses or books them: that is the dedicated wave's (D4, agenda de dependientes por WhatsApp).</summary>
public sealed partial class AgentRuntime
{
    List<string>? linkedNames;
    /// <summary>The first names of the children Hospital still lets this phone act for (MEN-2). Hospital is asked only when the contact has any.</summary>
    async Task<List<string>> LinkedNames(CancellationToken ct)
    {
        if (linkedNames is not null) return linkedNames;
        var found = new List<string>();
        foreach (var id in await db.ContactDependents.AsNoTracking().Where(x => x.ContactId == contact.Id).OrderBy(x => x.LinkedAt).Select(x => x.PatientId).ToListAsync(ct))
            try { if (await hospital.GetVerifiedPatientAsync(scope.Id, id, contact.Phone, ct, allowGuardian: true) is { VerifiedAsGuardian: true } child) found.Add(child.FirstName); }
            catch (Exception ex) when (ex is HospitalIntegrationException or HttpRequestException or JsonException) { }
        return linkedNames = found;
    }

    /// <summary>MEN-17: the last messages name a linked child by first name («la receta de Luis»), not only as «mi hijo».</summary>
    async Task<bool> NamesADependent(CancellationToken ct) =>
        await db.ContactDependents.AnyAsync(x => x.ContactId == contact.Id, ct)
        && (await LinkedNames(ct)).Any(name => System.Text.RegularExpressions.Regex.IsMatch(ActivityFeed.SearchText(heard), $@"\b{System.Text.RegularExpressions.Regex.Escape(ActivityFeed.SearchText(name))}\b"));
}
