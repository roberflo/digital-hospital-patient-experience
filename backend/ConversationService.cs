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
        var existing = await db.Messages.SingleOrDefaultAsync(x => x.RequestKey == requestKey, ct); if (existing is not null) { if (existing.ConversationId != id || existing.Body != body || existing.MediaId != mediaId || existing.Type != type) throw new ArgumentException("Clave de envío reutilizada"); return existing; }
        var conv = await db.Conversations.SingleAsync(x => x.Id == id, ct);
        await db.Entry(conv).ReloadAsync(ct);
        if (actingSubject is not null && conv.AssignedTo != actingSubject) throw new ArgumentException("La conversación se transfirió a otra persona. Revisa el responsable antes de responder.");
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
            db.Activities.Add(new Activity { TenantId = scope.Id, ConversationId = id, ContactId = conv.ContactId, Kind = "delivery", Actor = "Sistema", ActorRole = "system", Body = message.Status == "uncertain" ? "Entrega sin confirmar. Comprueba WhatsApp antes de volver a enviar."
                : !refused ? "El envío no está habilitado o fue rechazado localmente."
                : (ex as HttpRequestException)!.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden => "Recepción no está autorizada en WhatsApp; revisa la conexión del canal.",
                    System.Net.HttpStatusCode.TooManyRequests => "WhatsApp limitó los envíos; el mensaje no salió. Inténtalo en unos minutos.",
                    _ => "WhatsApp rechazó el envío; el mensaje no salió."
                } });
        }
        conv.LastMessage=body.Length>160?body[..160]:body;conv.Revision++; conv.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(CancellationToken.None); return message;
    }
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
