using System.Data;
using Microsoft.EntityFrameworkCore;
using Recepcion.Integrations;
namespace Recepcion;

/// <summary>Why a send cannot go out: <c>channel</c>, <c>window</c> or <c>paused</c>, with the text the person reads.</summary>
public record SendBlock(string Code, string Reason);
public sealed class ConversationService(CrmDb db, TenantScope scope, KapsoClient kapso)
{
    public async Task<Message> Send(Guid id, string body, string sender, string requestKey, string? mediaId = null, string type = "text", CancellationToken ct = default, string? actingSubject = null, CurrentUser? actor = null, Choices? choices = null, string? audit = null)
    {
        RequireKey(requestKey);
        using var lease = await Lock(id, ct);
        // RCT-18: the agent's first message of a session (none of its own in the last 24 h) says it is an automatic assistant. A replay of the same
        // send matches with or without it, so the key never reads as reused.
        var tenant = sender == "agent" && kapso.DisclosesAgent ? await db.Tenants.Where(x => x.Id == scope.Id).Select(x => new { x.Name, x.EmergencyPhone }).SingleAsync(ct) : null;
        var tenantName = tenant?.Name;
        var disclosure = tenantName is null ? null : Disclosure(tenantName);
        // The notice never comes in front of what to do in an emergency, nor asks to write PERSONA once a person has the conversation (a handoff,
        // a failed turn): it follows the message, without «Escribe PERSONA», and is left out if it would cost the message its buttons (reviews).
        var handoff = requestKey.StartsWith("handoff", StringComparison.Ordinal) || requestKey.StartsWith("failed:", StringComparison.Ordinal)
            || body.Contains("Si es una emergencia", StringComparison.Ordinal) || tenant?.EmergencyPhone is { Length: > 0 } phone && body.Contains(phone, StringComparison.Ordinal)
            // The triage question, in its text or as its button, is an emergency message too (review of round 2).
            || body.Contains(AgentGuard.EmergencyQuestion, StringComparison.OrdinalIgnoreCase) || choices?.Options.Any(o => o.Id == "EMERGENCIA") == true;
        var automatic = tenantName is null ? null : Automatic(tenantName);
        var existing = await db.Messages.SingleOrDefaultAsync(x => x.RequestKey == requestKey, ct); if (existing is not null) { if (existing.ConversationId != id || (existing.Body != body && existing.Body != disclosure + "\n\n" + body && existing.Body != body + "\n\n" + automatic) || existing.MediaId != mediaId || existing.Type != type) throw new ArgumentException("Clave de envío reutilizada"); return existing; }
        if (disclosure is not null && body != disclosure && type == "text" && !await db.Messages.AnyAsync(x => x.ConversationId == id && x.Sender == "agent" && x.CreatedAt > DateTimeOffset.UtcNow.AddHours(-24), ct)
            && await db.Tenants.AnyAsync(x => x.Id == scope.Id && x.Mode != "reminders", ct))
        {
            if (handoff) { if (choices is null || body.Length > Choices.MaxBody || body.Length + automatic!.Length + 2 <= Choices.MaxBody) body = body + "\n\n" + automatic; }
            // Too long to carry its buttons with the notice in front: the notice goes alone just before, so the buttons are not lost.
            else if (choices is not null && body.Length <= Choices.MaxBody && body.Length + disclosure.Length + 2 > Choices.MaxBody) await Send(id, disclosure, "agent", requestKey.Length <= 94 ? requestKey + ":aviso" : requestKey[..94] + ":aviso", ct: ct);
            else body = disclosure + "\n\n" + body;
        }
        var conv = await db.Conversations.SingleAsync(x => x.Id == id, ct);
        await db.Entry(conv).ReloadAsync(ct);
        if (actingSubject is not null && conv.AssignedTo != actingSubject) throw new ArgumentException("La conversación se transfirió a otra persona. Revise el responsable antes de responder.");
        var channel = await RequireSendable(conv, sender == "human", ct); var contact = await db.Contacts.SingleAsync(x => x.Id == conv.ContactId, ct);
        var message = new Message { TenantId = scope.Id, ConversationId = id, Body = body, Sender = sender, RequestKey = requestKey, MediaId = mediaId, Type = type, Status = "sending" }; db.Add(message);
        db.Activities.Add(new Activity { TenantId = scope.Id, ConversationId = id, ContactId = conv.ContactId,
            MessageId = message.Id, Kind = "response", Actor = sender == "agent" ? "Agente" : actor?.Name ?? "Equipo",
            ActorRole = sender == "agent" ? "agent_ai" : actor?.Role ?? "unknown", ActorSubject = sender == "agent" ? null : actor?.Subject,
            Body = type == "text" ? "Respuesta al paciente por WhatsApp." : "Archivo enviado al paciente por WhatsApp." });
        // M-1: the person's audit is saved with the message, before WhatsApp is called: a send that went out is audited exactly once.
        if (audit is not null && actor is not null) db.Audits.Add(new Audit { TenantId = scope.Id, Actor = actor.Subject, Action = audit, Resource = message.Id.ToString() });
        await db.SaveChangesAsync(ct);
        try
        {
            // The stored message is the text either way; buttons are how it is shown, and are dropped when the text is too long to carry them.
            message.ExternalId = await kapso.Send(channel.PhoneNumberId, contact.Phone, body, mediaId, type, ct, manual: sender == "human", interactive: choices is not null && type == "text" && body.Length <= Choices.MaxBody ? choices.ToWhatsApp(body) : null); message.Status = "sent";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException)
        {
            // A 4xx is Kapso refusing the message: nothing went out. Otherwise the remote operation may have
            // succeeded. Either way retain the attempted message and never retry automatically.
            var refused = ex is HttpRequestException { StatusCode: { } code } && (int)code is >= 400 and < 500;
            message.Status = ex is ArgumentException || refused ? "failed" : "uncertain"; conv.Status = "human";
            Failed(conv, message, ex, refused);
        }
        conv.LastMessage=body.Length>160?body[..160]:body;conv.Revision++; conv.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(CancellationToken.None); return message;
    }
    /// <summary>The delivery note of a send that failed or is in doubt, by what Kapso answered (never retried).</summary>
    void Failed(Conversation conv, Message message, Exception ex, bool refused) =>
            db.Activities.Add(new Activity { TenantId = scope.Id, ConversationId = conv.Id, ContactId = conv.ContactId, Kind = "delivery", Actor = "Sistema", ActorRole = "system", Body = message.Status == "uncertain" ? "Entrega sin confirmar. Compruebe WhatsApp antes de volver a enviar."
                : !refused ? "El envío no está habilitado o fue rechazado localmente."
                : (ex as HttpRequestException)!.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden => "Recepción no está autorizada en WhatsApp; revise la conexión del canal.",
                    System.Net.HttpStatusCode.TooManyRequests => "WhatsApp limitó los envíos; el mensaje no salió. Inténtelo en unos minutos.",
                    _ => "WhatsApp rechazó el envío; el mensaje no salió."
                } });
    /// <summary>D5 (D-3): what a template send asked for, compared on a replay. Kept in <see cref="Message.MediaName"/> of a «template» message.
    /// ponytail: a file-name column reused; a column of its own the day something else needs the template's body.</summary>
    public static string TemplateRequest(string name, Guid? appointmentId) => name + "@" + (appointmentId?.ToString("D") ?? "-");
    /// <summary>D5 (RCT-9, RCT-10): the inbox's template, once every refusal has been checked by the caller under this conversation's lock. The message
    /// (the exact preview), the person's audit and the activity are saved before Kapso is called; a failure is «failed» or «uncertain», never retried.</summary>
    public async Task<Message> SendTemplate(Guid id, CatalogEntry entry, IReadOnlyDictionary<string, string> values, string preview, string request, string requestKey, string language, CurrentUser actor, CancellationToken ct = default)
    {
        RequireKey(requestKey);
        using var lease = await Lock(id, ct);
        var conv = await db.Conversations.SingleAsync(x => x.Id == id, ct); await db.Entry(conv).ReloadAsync(ct);
        var channel = await db.Channels.SingleAsync(x => x.Id == conv.ChannelId, ct); var contact = await db.Contacts.SingleAsync(x => x.Id == conv.ContactId, ct);
        var message = new Message { TenantId = scope.Id, ConversationId = id, Body = preview, Sender = "human", RequestKey = requestKey, Type = "template", MediaName = request, Status = "sending" }; db.Add(message);
        db.Activities.Add(new Activity { TenantId = scope.Id, ConversationId = id, ContactId = conv.ContactId, MessageId = message.Id, Kind = "response", Actor = actor.Name, ActorRole = actor.Role, ActorSubject = actor.Subject,
            Body = $"Plantilla «{entry.Purpose}» enviada por WhatsApp." });
        db.Audits.Add(new Audit { TenantId = scope.Id, Actor = actor.Subject, Action = "message.template_sent", Resource = message.Id.ToString() });
        await db.SaveChangesAsync(ct);
        try
        {
            message.ExternalId = (await kapso.SendTemplate(channel.PhoneNumberId, contact.Phone, entry.Name, language, entry.Parameters.Select(p => (p, values[p])).ToList(), ct)).Id; message.Status = "sent";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException)
        {
            var refused = ex is HttpRequestException { StatusCode: { } code } && (int)code is >= 400 and < 500;
            message.Status = ex is ArgumentException || refused ? "failed" : "uncertain";
            Failed(conv, message, ex, refused);
        }
        conv.LastMessage = preview.Length > 160 ? preview[..160] : preview; conv.Revision++; conv.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(CancellationToken.None); return message;
    }
    /// <summary>RCT-18 (OQ-D5-5): what the agent says first in each session. Tuteo, like the rest of its messages (A-5).</summary>
    public static string Disclosure(string tenant) => $"Soy el asistente automático de *{tenant}*. Escribe PERSONA para hablar con alguien.";
    /// <summary>The notice at the end of a handoff: that it was automatic, without asking for what already happened.</summary>
    public static string Automatic(string tenant) => $"Soy el asistente automático de *{tenant}*.";
    public static void RequireKey(string requestKey) { if (string.IsNullOrWhiteSpace(requestKey) || requestKey.Length > 100) throw new ArgumentException("Idempotency-Key requerido"); }
    /// <summary>What every send needs, checked by Send and, before it changes the conversation, by whoever takes it to reply (INV-5).</summary>
    public async Task<Channel> RequireSendable(Conversation conv, bool manual, CancellationToken ct = default)
    {
        var channel = await db.Channels.SingleAsync(x => x.Id == conv.ChannelId, ct);
        if (SendBlock(conv, channel, manual) is { } block) throw new ArgumentException(block.Reason);
        return channel;
    }
    /// <summary>The one rule RequireSendable enforces, readable without throwing: the inbox shows it before anyone types (MR-48).</summary>
    public SendBlock? SendBlock(Conversation conv, Channel channel, bool manual)
    {
        if (!channel.Enabled) return new("channel", "Este número está desactivado. Un administrador puede activarlo en WhatsApp.");
        if (!Rules.WithinWindow(conv.LastInboundAt, DateTimeOffset.UtcNow)) return new("window", "Ventana de 24 horas cerrada: WhatsApp solo permite enviar plantillas aprobadas hasta que el paciente vuelva a escribir.");
        if (!kapso.CanSend(manual)) return new("paused", KapsoClient.PausedReason(manual));
        return null;
    }
    public Task<IDisposable> Lock(Guid id, CancellationToken ct = default) => Lock(db, id, ct);
    /// <summary>Session-level advisory lock on <paramref name="id"/>; re-entrant on the same context's connection.</summary>
    public static async Task<IDisposable> Lock(CrmDb db, Guid id, CancellationToken ct = default)
    {
        await db.Database.OpenConnectionAsync(ct);
        var conn = db.Database.GetDbConnection(); var cmd = conn.CreateCommand(); cmd.CommandText = "SELECT pg_advisory_lock(@id)";
        var p = cmd.CreateParameter(); p.ParameterName = "id"; p.Value = BitConverter.ToInt64(id.ToByteArray(), 0); cmd.Parameters.Add(p); await cmd.ExecuteNonQueryAsync(ct); cmd.Dispose();
        return new Lease(conn, (long)p.Value);
    }
    /// <summary>Like <see cref="Lock(CrmDb, Guid, CancellationToken)"/>, but null at once when someone else holds it.</summary>
    public static async Task<IDisposable?> TryLock(CrmDb db, Guid id, CancellationToken ct = default)
    {
        await db.Database.OpenConnectionAsync(ct);
        var conn = db.Database.GetDbConnection(); using var cmd = conn.CreateCommand(); cmd.CommandText = "SELECT pg_try_advisory_lock(@id)";
        var p = cmd.CreateParameter(); p.ParameterName = "id"; p.Value = BitConverter.ToInt64(id.ToByteArray(), 0); cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is true ? new Lease(conn, (long)p.Value) : null;
    }
    sealed class Lease(System.Data.Common.DbConnection connection, long key) : IDisposable
    {
        public void Dispose() { if (connection.State == ConnectionState.Open) { using var cmd = connection.CreateCommand(); cmd.CommandText = "SELECT pg_advisory_unlock(@id)"; var p = cmd.CreateParameter(); p.ParameterName = "id"; p.Value = key; cmd.Parameters.Add(p); cmd.ExecuteNonQuery(); } }
    }
}
