using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

/// <summary>A guardian acting for their children over WhatsApp (docs/agent-menores.md): «¿Para quién?», the child's registration, and the keys
/// the model chooses a child by. Whether this phone still acts for a child is Hospital's answer on every read (MEN-2); nothing clinical of a
/// child is ever read here (INV-M2).</summary>
public sealed partial class AgentRuntime
{
    /// <summary>D4: the tenant switch «agenda de dependientes por WhatsApp» (<see cref="Attention.Dependents"/>), read here and nowhere else.
    /// Off (the default) no child is offered, listed or chosen over WhatsApp, and <see cref="ToReception"/> hands any appointment for a child to a person.</summary>
    bool DependentsOn => attention.Dependents;
    const string ChildReason = "Cita para un hijo o hija por WhatsApp: este hospital agenda a los dependientes en recepción (agenda de dependientes por WhatsApp apagada, docs/agent-menores.md D4).",
        ChildMessage = "Para agendar a su hijo/a le atiende una persona de recepción en un momento.";
    /// <summary>D4, switch off: the writer spoke of booking a child («para mi hijo», kept for the session until «para mí») or a child was chosen.
    /// Then no card, list or child form follows: reception takes it. True when handed over; the writer's own booking is untouched.</summary>
    async Task<bool> ToReception(bool childChosen, CancellationToken ct)
    {
        if (DependentsOn || !(forChild || childChosen)) return false;
        db.PendingActions.RemoveRange(await Open("for_whom").ToListAsync(ct));
        await OfferPerson(ChildReason, ChildMessage, ct); return true;
    }

    List<(string Key, Guid PatientId, string Name)>? current;
    /// <summary>This contact's dependents Hospital still lets this phone act for, keyed D1, D2… for this turn (MEN-13, MEN-16); none while
    /// <see cref="DependentsOn"/> is off. A child who turned 18, or a record Hospital cannot read now, is simply not offered.</summary>
    async Task<List<(string Key, Guid PatientId, string Name)>> Dependents(CancellationToken ct) => DependentsOn ? await Verified(ct) : [];
    /// <summary>The children linked to this contact that Hospital still lets this phone act for, whatever the switch: MEN-17 closes their
    /// prescriptions either way. Hospital is asked only when the contact has dependents at all.</summary>
    async Task<List<(string Key, Guid PatientId, string Name)>> Verified(CancellationToken ct)
    {
        if (current is not null) return current;
        var ids = await db.ContactDependents.AsNoTracking().Where(x => x.ContactId == contact.Id).OrderBy(x => x.LinkedAt).Select(x => x.PatientId).ToListAsync(ct);
        var found = new List<(string, Guid, string)>();
        if (ids.Count > 0 && !await DentalOnly(ct)) return current = found; // Riesgo 4: the links stay in the CRM; WhatsApp does not act on them here
        foreach (var id in ids)
            try { if (await hospital.GetVerifiedPatientAsync(scope.Id, id, contact.Phone, ct, allowGuardian: true) is { VerifiedAsGuardian: true } child) found.Add(($"D{found.Count + 1}", id, child.FirstName)); }
            catch (Exception ex) when (ex is HospitalIntegrationException or HttpRequestException or JsonException) { }
        return current = found;
    }

    /// <summary>MEN-17: the last messages name a child this phone acts for by first name («la receta de Luis»), not only as «mi hijo».</summary>
    async Task<bool> NamesADependent(CancellationToken ct) =>
        await db.ContactDependents.AnyAsync(x => x.ContactId == contact.Id, ct)
        && (await Verified(ct)).Any(c => System.Text.RegularExpressions.Regex.IsMatch(ActivityFeed.SearchText(heard), $@"\b{System.Text.RegularExpressions.Regex.Escape(ActivityFeed.SearchText(c.Name))}\b"));

    /// <summary>MEN-12: «¿Para quién es la cita?» as a list. The keys are kept by the server with the question, so a tap only ever names a child
    /// this phone was offered; <paramref name="slot"/> is the hour already tapped, if any.</summary>
    async Task AskForWhom(string? slot, CancellationToken ct)
    {
        var children = await Dependents(ct);
        var keys = new JsonObject(); foreach (var (key, id, name) in children) keys[key] = new JsonObject { ["patientId"] = id.ToString(), ["name"] = name };
        List<Choice> options = [new("PARA YO", contact.PatientId is null ? "Para mí (registrarme)" : "Para mí", contact.PatientId is null ? "Te registro y agendo tu cita" : null),
            .. children.Select(c => new Choice($"PARA {c.Key}", c.Name.Length > 24 ? c.Name[..24] : c.Name, "Menor a tu cargo"))];
        if (children.Count < ContactDependent.Max) options.Add(new("PARA NUEVO", "Otro niño o niña", "Registrar a un menor a tu cargo"));
        Hold("for", "", new JsonObject { ["keys"] = keys, ["slot"] = slot }.ToJsonString(Json), ProposalLife); await db.SaveChangesAsync(ct);
        await Reply("¿Para quién es la cita?", ct, new Choices(options, "Elegir"));
    }

    /// <summary>The answer to «¿Para quién?»: only a key the server issued with the question still open.</summary>
    async Task ForWhom(string key, CancellationToken ct)
    {
        if (key != "YO" && await ToReception(true, ct)) return; // D4: a list issued while the switch was on
        var asked = await Open("for").OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        var body = asked is null ? null : JsonNode.Parse(asked.Body);
        var slot = body?["slot"]?.GetValue<string>();
        var child = key is "YO" or "NUEVO" ? null : body?["keys"]?[key];
        if (asked is null || (key is not ("YO" or "NUEVO") && child is null)) { await conversations.Send(conv.Id, "Esa opción ya venció.\n¿En qué te ayudo?", "agent", "agent:" + job.Id, ct: ct, choices: MenuNow); return; }
        await Consume(asked, ct);
        db.PendingActions.RemoveRange(await Open("for_whom").ToListAsync(ct));
        if (key == "NUEVO") { await StartChildForm(slot, ct); return; }
        if (key == "YO") Hold("for_whom", "YO", "", ProposalLife);
        else Hold("for_whom", child!["patientId"]!.GetValue<string>(), child["name"]!.GetValue<string>(), ProposalLife);
        await db.SaveChangesAsync(ct);
        if (slot is not null && AgentGuard.SlotChoice(slot) is { } tapped) { await ProposeTapped(tapped, slot, ct); return; }
        await OfferSlots(true, null, ct);
    }

    /// <summary>docs/agent-menores.md Riesgo 4 and OQ-M-5: a guardian sees and books a child's appointments only where every one of them is dental,
    /// which is all the specialist's decision accepted. A hospital whose professionals' disciplines Hospital does not say counts as not dental.</summary>
    // ponytail: hospital-wide gate. A multi-specialty hospital gets no dependents over WhatsApp until Riesgo 4 says which services the guardian may see.
    async Task<bool> DentalOnly(CancellationToken ct) => await hospital.ClinicianDisciplines(scope.Id, ct) is { Count: > 0 } known && known.Values.All(d => d == "dentistry");

    /// <summary>Why a child cannot be registered over WhatsApp here, as the reason for reception and the message for the guardian; null when they can.
    /// Asked when the form opens and again on Confirmar, so a ninth child or a hospital that changed is not registered meanwhile.</summary>
    async Task<(string Reason, string Message)?> NoChildRegistration(CancellationToken ct) =>
        attention.Unregistered == "person" ? (NewChildReason, NewPatientMessage) // MEN-19
        : !await DentalOnly(ct) ? (NotDentalReason, "Para registrar a un menor, recepción te ayuda.")
        : await db.ContactDependents.CountAsync(x => x.ContactId == contact.Id, ct) >= ContactDependent.Max ? ($"El contacto ya tiene {ContactDependent.Max} dependientes y quiere registrar a otro menor.", "Para registrar a otro menor, recepción te ayuda.") // MEN-3
        : null;
    const string NotDentalReason = "Registro de un menor por WhatsApp: los dependientes por WhatsApp sólo se atienden en hospitales con atención dental únicamente (agent-menores.md Riesgo 4).";

    /// <summary>«Otro niño o niña», or a child's registration the model started: the form in guardian mode, unless <see cref="NoChildRegistration"/> says no.</summary>
    async Task StartChildForm(string? slot, CancellationToken ct)
    {
        if (await NoChildRegistration(ct) is { } no) { await OfferPerson(no.Reason, no.Message, ct); return; }
        var (state, prompt, options) = Intake.StartChild(slot); Trace("start_registration");
        Hold("intake", "", JsonSerializer.Serialize(state, Json), IntakeLife); await db.SaveChangesAsync(ct);
        await Reply(prompt, ct, options);
    }
    /// <summary>MEN-16: this phone no longer acts for the child (Hospital: they turned 18 or the guardianship was withdrawn; or the CRM unlinked them).</summary>
    async Task NoLongerGuardian(string? name, CancellationToken ct)
    {
        db.PendingActions.RemoveRange(await Open("for_whom").ToListAsync(ct));
        // The phone is not told why: «ya es mayor de edad» would be false for a guardianship withdrawn, and would confirm the child to whoever lost it.
        await OfferPerson("Acción de agenda para un dependiente que ya no consta para este teléfono (Hospital ya no lo reconoce como tutor —mayoría de edad o tutela retirada— o el equipo lo desvinculó en el CRM).", $"Para las citas de *{name}*, recepción te ayuda.", ct);
    }
    const string AdultReason = "Registro por WhatsApp de una persona adulta como menor: los adultos se registran desde su propio número.", AdultMessage = "Esa fecha es de una persona adulta: puede escribirnos desde su propio número, o pasar a recepción.";
    /// <summary>OQ-M-6: the writer gave a minor's date as their own.</summary>
    const string MinorReason = "Registro por WhatsApp de una persona menor de 18 años sin su tutor: requiere recepción.", MinorMessage = "Para registrar a un menor de 18 años hace falta que su mamá, papá o tutor nos escriba desde su teléfono, o pasa a recepción.";
    const string NewChildReason = "Registro de un menor por WhatsApp: este hospital registra a los pacientes nuevos en recepción.";

    /// <summary>MEN-9: the card of a child's registration, from the server. Hospital is not contacted here.</summary>
    async Task ProposeChildRegistration(Intake form, CancellationToken ct)
    {
        if (proposal is not null) throw new ArgumentException("Una propuesta por turno");
        var born = DateOnly.ParseExact(form.BirthDate!, "yyyy-MM-dd");
        var self = form.EmergencySelf == true;
        var payload = new JsonObject
        {
            ["action"] = "register_child", ["givenNames"] = Rules.Required(form.GivenNames, 100), ["familyNames"] = Rules.Required(form.FamilyNames, 100), ["birthDate"] = form.BirthDate, ["sex"] = form.Sex,
            ["guardianName"] = Rules.Required(form.GuardianName), ["guardianRelationship"] = Rules.Required(form.GuardianRelationship, 60),
            ["emergencyName"] = self ? form.GuardianName : Rules.Required(form.EmergencyName), ["emergencyRelationship"] = self ? form.GuardianRelationship : Rules.Required(form.EmergencyRelationship, 60),
            ["emergencyPhone"] = self ? Rules.StoredPhone(contact.Phone) : Rules.TypedPhone(form.EmergencyPhone!), ["emergencySelf"] = self
        };
        var booking = "";
        if (form.Slot is not null && AgentGuard.SlotChoice(form.Slot) is { } chosen && Future(chosen.StartsAt) is { } start)
        {
            payload["startsAt"] = start.ToString("O"); payload["doctorId"] = (Guid.TryParse(channel.DoctorId, out var channelDoctor) ? channelDoctor : chosen.Doctor).ToString(); payload["durationMinutes"] = chosen.Minutes;
            if (chosen.Name.Length > 0) payload["doctorName"] = chosen.Name;
            withHour = true; booking = $"*Cita:* {When(start)}{(chosen.Name.Length > 0 ? $"\n*Con:* {chosen.Name}" : "")}\n\n";
        }
        var code = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        db.PendingActions.RemoveRange(await Cards(ct));
        Hold("proposal", code, payload.ToJsonString(Json), ProposalLife); await db.SaveChangesAsync(ct);
        summary = $"Registro de *{payload["givenNames"]} {payload["familyNames"]}*, {(form.Sex == "female" ? "nacida" : "nacido")} el *{born.Day} de {Months[born.Month - 1]} de {born.Year}*.\n"
            + $"Tutor legal: *{payload["guardianName"]}* ({payload["guardianRelationship"]}), este número.\n"
            + (self ? "" : $"Contacto de emergencia: {payload["emergencyName"]} ({payload["emergencyRelationship"]}), {payload["emergencyPhone"]}\n")
            + "\n" + booking + "¿Lo confirmo?";
        proposal = code; second = "Corregir datos";
    }

    /// <summary>MEN-9, MEN-10, MEN-11: the child's record in Hospital with this phone as their guardian's, verified through the guardian path and
    /// linked as a dependent. Null when nothing was linked (a possible duplicate, never forced). <see cref="Contact.PatientId"/> is not touched (INV-M5).</summary>
    async Task<Guid?> RegisterChild(JsonElement p, string? wanted, string key, CancellationToken ct)
    {
        string Field(string name) => p.GetProperty(name).GetString()!;
        var first = Field("givenNames").Split(' ')[0];
        // The cap of MEN-3 is counted and the row inserted under the contact's lock, as DependentService.Link does: two conversations of one contact cannot both pass it.
        using var lease = await conversations.Lock(contact.Id, ct);
        if (await NoChildRegistration(ct) is { } no) { await OfferPerson(no.Reason, no.Message, ct); return null; }
        var registered = await hospital.RegisterPatientAsync(scope.Id, new HospitalPatientRegistration(Field("givenNames"), Field("familyNames"), DateOnly.ParseExact(Field("birthDate"), "yyyy-MM-dd"), Field("sex"), contact.Phone,
            Field("emergencyName"), Field("emergencyRelationship"), Field("emergencyPhone"), new HospitalGuardianInput(Field("guardianName"), Field("guardianRelationship"))), key, ct);
        if (!registered.Created || registered.PatientId is not { } child) { await OfferPerson("Registro de menor por WhatsApp detenido: Hospital encontró un posible expediente existente. Recepción debe revisarlo y vincularlo como dependiente." + (wanted is null ? "" : $" Quería cita el {wanted}."), $"Encontré un expediente que podría ser de {first}.\nVincularlo le toca a recepción.", ct); return null; }
        unverified = child; await hospital.GetVerifiedPatientAsync(scope.Id, child, contact.Phone, ct, allowGuardian: true); unverified = null;
        db.ContactDependents.Add(new ContactDependent { TenantId = scope.Id, ContactId = contact.Id, PatientId = child, Source = "whatsapp", LinkedBy = "agent" });
        db.Activities.Add(new Activity { TenantId = scope.Id, ConversationId = conv.Id, ContactId = contact.Id, Kind = "dependent_registered", Actor = "Agente", ActorRole = "agent_ai",
            Body = $"Registro de menor por WhatsApp: tutor declarado *{Field("guardianName")} ({Field("guardianRelationship")})*. Verificar DUI del tutor y partida de nacimiento del menor en la primera visita. Referencia Hospital: {child}." });
        await db.SaveChangesAsync(ct);
        return child;
    }
}
