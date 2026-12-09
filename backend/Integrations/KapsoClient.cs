using System.Net.Http.Headers;
using System.Text.Json;
namespace Recepcion.Integrations;

public sealed class KapsoClient(HttpClient http, IConfiguration config)
{
    public async Task<string> EnsureCustomer(Guid tenantId, string name, CancellationToken ct = default)
    {
        // Recover a previous successful creation if the response or local commit was lost.
        var externalId = tenantId.ToString();
        var list = await Platform(HttpMethod.Get, "customers?external_customer_id=" + externalId, null, ct);
        var matches = list.GetProperty("data").EnumerateArray().Where(x => x.GetProperty("external_customer_id").GetString() == externalId).ToArray();
        if (matches.Length > 1) throw new ArgumentException("Hay varios clientes Kapso asociados al hospital; resuelve la asociación antes de continuar");
        if (matches.Length == 1) return matches[0].GetProperty("id").GetString()!;
        var created = await Platform(HttpMethod.Post, "customers", new { customer = new { name, external_customer_id = externalId } }, ct);
        return created.GetProperty("data").GetProperty("id").GetString()!;
    }
    public async Task<JsonElement> Platform(HttpMethod method, string path, object? body = null, CancellationToken ct = default, bool general = false)
    {
        using var req = new HttpRequestMessage(method, "https://api.kapso.ai/platform/v1/" + path);
        req.Headers.Add("X-API-Key", general ? GeneralKey() : config["KAPSO_API_KEY"] ?? throw new ArgumentException("Kapso no configurado"));
        if (body is not null) req.Content = JsonContent.Create(body);
        using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode(); return await res.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
    public async Task<string> Send(string number, string phone, string body, string? mediaId = null, string type = "text", CancellationToken ct = default, bool manual = false, object? interactive = null)
    {
        RequireSending(manual);
        if (interactive is not null) type = "interactive";
        var payload = new Dictionary<string, object> { { "messaging_product", "whatsapp" }, { "to", Rules.WhatsAppTo(phone) }, { "type", type } };
        payload[type] = interactive ?? (type == "text" ? new { body } : new Dictionary<string, object> { { "id", mediaId ?? throw new ArgumentException("Archivo requerido") } });
        using var req = Request(HttpMethod.Post, $"{number}/messages"); req.Content = JsonContent.Create(payload);
        using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode();
        try
        {
            var json = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("messages", out var sent) && sent.ValueKind == JsonValueKind.Array && sent.GetArrayLength() > 0
                && sent[0].ValueKind == JsonValueKind.Object && sent[0].TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } value) return value;
        }
        catch (JsonException) { }
        // Accepted but unreadable: it may have gone out, so the caller treats it like a 5xx (uncertain, never retried).
        throw new HttpRequestException("Kapso aceptó el envío sin devolver el id del mensaje");
    }
    /// <summary>A01: the inbound messages of <paramref name="number"/> between two instants, one page at a time (100 each), each with the cursor of
    /// the next; it ends when Kapso gives none.</summary>
    public async IAsyncEnumerable<(JsonElement[] Items, string? After)> Inbound(string number, DateTimeOffset since, DateTimeOffset until, string? after = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        // The shape is docs.kapso.ai's example (data[], paging.cursors.after), not yet seen from a real number (G0). A page without data[] is
        // Kapso's error, never «nothing more»: the pass fails and its window is asked again.
        static string Iso(DateTimeOffset t) => Uri.EscapeDataString(t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
        do
        {
            using var req = Request(HttpMethod.Get, $"{Uri.EscapeDataString(number)}/messages?direction=inbound&since={Iso(since)}&until={Iso(until)}&limit=100&fields=kapso()" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after)));
            using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode();
            var page = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (page.ValueKind != JsonValueKind.Object || !page.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Kapso listed messages without data");
            after = page.TryGetProperty("paging", out var paging) && paging.ValueKind == JsonValueKind.Object && paging.TryGetProperty("cursors", out var cursors) && cursors.ValueKind == JsonValueKind.Object
                && cursors.TryGetProperty("after", out var next) && next.ValueKind == JsonValueKind.String && next.GetString() is { Length: > 0 } value ? value : null;
            yield return (data.EnumerateArray().Select(x => x.Clone()).ToArray(), after);
        } while (after is not null);
    }
    public async Task<JsonElement> ReminderTemplate(string number, string name, string language, CancellationToken ct = default, bool general = false)
    {
        var waba = await Waba(number, general, ct);
        using var req = Request(HttpMethod.Get, general, Uri.EscapeDataString(waba) + "/message_templates?name=" + Uri.EscapeDataString(name) + "&limit=100");
        using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode();
        var payload = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
        return payload.GetProperty("data").EnumerateArray().FirstOrDefault(t => t.GetProperty("name").GetString() == name && t.GetProperty("language").GetString() == language);
    }
    async Task<string> Waba(string number, bool general, CancellationToken ct)
    {
        var raw = await Platform(HttpMethod.Get, "whatsapp/phone_numbers/" + Uri.EscapeDataString(number), ct: ct, general: general);
        var data = raw.TryGetProperty("data", out var d) ? d : raw;
        // A number Kapso reports without its WhatsApp Business account is the provider's error, said on the screen (400), never a 500 (review minor 5).
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("business_account_id", out var account) && account.ValueKind == JsonValueKind.String && account.GetString() is { Length: > 0 } value
            ? value : throw new ArgumentException("Kapso no reporta la cuenta de WhatsApp Business de este número; revisa su conexión en Kapso.");
    }
    /// <summary>D5 (RCT-2): every template of the number's WhatsApp Business account, in one listing (Kapso pages it by <c>paging.cursors.after</c>,
    /// like <see cref="Inbound"/>). The caller picks the catalogue's by name and language.</summary>
    public async Task<IReadOnlyList<JsonElement>> Templates(string number, CancellationToken ct = default)
    {
        var waba = Uri.EscapeDataString(await Waba(number, false, ct)); var all = new List<JsonElement>(); string? after = null;
        // ponytail: ten pages (1000 templates) at most; a WABA with more is not a clinic's.
        for (var page = 0; page < 10; page++)
        {
            using var req = Request(HttpMethod.Get, waba + "/message_templates?limit=100" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after)));
            using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode();
            var payload = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Kapso listed templates without data");
            all.AddRange(data.EnumerateArray().Select(x => x.Clone()));
            after = payload.TryGetProperty("paging", out var paging) && paging.ValueKind == JsonValueKind.Object && paging.TryGetProperty("cursors", out var cursors) && cursors.ValueKind == JsonValueKind.Object
                && cursors.TryGetProperty("after", out var next) && next.ValueKind == JsonValueKind.String && next.GetString() is { Length: > 0 } value && paging.TryGetProperty("next", out _) ? value : null; // Graph keeps the cursor on the last page; only «next» says there is another
            if (after is null) break;
        }
        return all;
    }
    /// <summary>The catalogue template named <paramref name="entry"/> as Meta lists it in <paramref name="templates"/> for <paramref name="language"/>; default when absent.</summary>
    public static JsonElement Find(IEnumerable<JsonElement> templates, CatalogEntry entry, string language) =>
        templates.FirstOrDefault(t => t.ValueKind == JsonValueKind.Object && WhatsAppEndpoints.Get(t, "name") == entry.Name && WhatsAppEndpoints.Get(t, "language") == language);
    /// <summary>D5 (RCT-1, AVC-1): the one shape a catalogue template may have when it is sent: APPROVED, UTILITY, NAMED; a BODY with exactly the
    /// entry's parameters and a FOOTER that offers BAJA; nothing else (no header, buttons or URL). <see cref="ReminderLabels"/> stays the reminders'.</summary>
    public static bool CatalogTemplate(JsonElement template, CatalogEntry entry)
    {
        if (template.ValueKind != JsonValueKind.Object || WhatsAppEndpoints.Get(template, "status") != "APPROVED" || WhatsAppEndpoints.Get(template, "category") != "UTILITY"
            || WhatsAppEndpoints.Get(template, "parameter_format") != "NAMED" || !template.TryGetProperty("components", out var components) || components.ValueKind != JsonValueKind.Array) return false;
        var parts = components.EnumerateArray().ToArray();
        if (parts.Length != 2 || parts.Any(c => c.ValueKind != JsonValueKind.Object) || WhatsAppEndpoints.Get(parts[0], "type") != "BODY" || WhatsAppEndpoints.Get(parts[1], "type") != "FOOTER") return false;
        var body = WhatsAppEndpoints.Get(parts[0], "text") ?? ""; var footer = WhatsAppEndpoints.Get(parts[1], "text") ?? "";
        if ((body + footer).Contains("http", StringComparison.OrdinalIgnoreCase) || (body + footer).Contains("www.", StringComparison.OrdinalIgnoreCase) || !footer.Contains("BAJA", StringComparison.Ordinal)) return false;
        return System.Text.RegularExpressions.Regex.Matches(body, @"\{\{([a-z_]+)\}\}").Select(m => m.Groups[1].Value).Order().SequenceEqual(entry.Parameters.Order())
            && !System.Text.RegularExpressions.Regex.IsMatch(System.Text.RegularExpressions.Regex.Replace(body, @"\{\{[a-z_]+\}\}", ""), @"\{\{|\}\}");
    }
    /// <summary>The FOOTER the patient reads under the body (Meta's when listed, else the catalogue's BAJA line).</summary>
    public static string Footer(JsonElement template) =>
        template.ValueKind == JsonValueKind.Object && template.TryGetProperty("components", out var c) && c.ValueKind == JsonValueKind.Array
        && c.EnumerateArray().FirstOrDefault(x => WhatsAppEndpoints.Get(x, "type") == "FOOTER") is { ValueKind: JsonValueKind.Object } f && WhatsAppEndpoints.Get(f, "text") is { } text ? text : TemplateCatalog.OptOut;
    /// <summary>The text the patient reads: the template's BODY (Meta's when listed, else the catalogue's) with <paramref name="values"/> in place.</summary>
    public static string Preview(JsonElement template, CatalogEntry entry, IReadOnlyDictionary<string, string> values)
    {
        var body = template.ValueKind == JsonValueKind.Object && template.TryGetProperty("components", out var c) && c.ValueKind == JsonValueKind.Array
            && c.EnumerateArray().FirstOrDefault(x => WhatsAppEndpoints.Get(x, "type") == "BODY") is { ValueKind: JsonValueKind.Object } b && WhatsAppEndpoints.Get(b, "text") is { } text ? text : entry.Body;
        return System.Text.RegularExpressions.Regex.Replace(body, @"\{\{([a-z_]+)\}\}", m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
    }
    /// <summary>The general number's windows (S3): its own templates, with the clinic's phone; the day before has one «Cancelar cita» (A13, A-P1).</summary>
    public const string GeneralDayWindow="general_day_before", GeneralHourWindow="general_hour_before";
    public const string GeneralDayTemplate="recepcion_cita_general_dia_anterior_v1", GeneralHourTemplate="recepcion_cita_general_una_hora_v1";
    /// <summary>The opt-out quick reply (S5): it does what a written BAJA does on that number (INV-11).</summary>
    public const string StopButton="No más recordatorios";
    /// <summary>The quick replies each window may carry, in order: the earlier template's and the S5 one's, which ends in <see cref="StopButton"/>.</summary>
    static string[][] WindowButtons(string window)=>window switch{
        "day_before"=>[["Confirmar","Cambiar fecha","Cancelar"],["Confirmar","Cambiar fecha","Cancelar",StopButton]],
        "hour_before"=>[[],["Necesito reprogramar","Cancelar cita",StopButton]],
        GeneralDayWindow=>[["Cancelar cita"],["Cancelar cita",StopButton]],
        GeneralHourWindow=>[[],[StopButton]],
        _=>[]};
    /// <summary>The shape a reminder template must have for its window: a BODY, an optional FOOTER (never in the clinic's hour before) and,
    /// when the window has them, exactly one of its quick-reply lists, in that order. Every template offers a way out (INV-10): the
    /// «No más recordatorios» button, or BAJA in the BODY or the FOOTER. The general number's windows also name {{telefono}}.
    /// Anything else (a header, a URL or phone button, another parameter) is refused.</summary>
    public static bool ValidReminderTemplate(JsonElement template, string window) => ReminderLabels(template, window) is not null;
    /// <summary>The quick-reply labels of a template valid for <paramref name="window"/>, in order (empty when it has none); null when it is not valid.</summary>
    static string[]? ReminderLabels(JsonElement template, string window)
    {
        if (template.ValueKind != JsonValueKind.Object || !template.TryGetProperty("status",out var status) || status.GetString() != "APPROVED"
            || !template.TryGetProperty("category",out var category) || category.GetString() != "UTILITY"
            || !template.TryGetProperty("parameter_format",out var format) || format.GetString() != "NAMED"
            || !template.TryGetProperty("components",out var components) || components.ValueKind != JsonValueKind.Array) return null;
        var types=components.EnumerateArray().Select(c=>c.GetProperty("type").GetString()).ToArray();
        var general=window is GeneralDayWindow or GeneralHourWindow;
        var hasFooter=types.Length>1&&types[1]=="FOOTER";
        var hasButtons=types.Length>1&&types[^1]=="BUTTONS";
        if(!types.SequenceEqual(new[]{"BODY"}.Concat(hasFooter?["FOOTER"]:[]).Concat(hasButtons?["BUTTONS"]:[]))||hasFooter&&window=="hour_before")return null;
        string?[] labels=[];
        if(hasButtons&&!(components[types.Length-1].TryGetProperty("buttons",out var list)&&list.ValueKind==JsonValueKind.Array
            &&(labels=list.EnumerateArray().Select(b=>b.GetProperty("type").GetString()=="QUICK_REPLY"?b.GetProperty("text").GetString():null).ToArray()).Length>0))return null;
        if(WindowButtons(window).FirstOrDefault(allowed=>labels.SequenceEqual(allowed)) is not {} valid)return null;
        var text=components[0].GetProperty("text").GetString()??"";
        var parameters=System.Text.RegularExpressions.Regex.Matches(text,@"\{\{([a-z_]+)\}\}").Select(m=>m.Groups[1].Value).Order().ToArray();
        var footer=hasFooter?components[1].GetProperty("text").GetString()??"":"";
        return parameters.SequenceEqual(general?new[]{"fecha","hora","hospital","telefono"}:new[]{"fecha","hora","hospital"})
            &&(valid.Contains(StopButton)||(text+"\n"+footer).Contains("BAJA",StringComparison.Ordinal))?valid:null;
    }
    /// <summary>The approved template's quick-reply labels, in order, so the send composes its payloads from what Meta will show (S5,
    /// criterio 45); null when Meta does not report it APPROVED with its window's shape.</summary>
    public async Task<string[]?> ReminderTemplateApproved(string number,string name,string language,string window,CancellationToken ct=default,bool general=false) => ReminderLabels(await ReminderTemplate(number,name,language,ct,general),window);
    /// <summary>Sends an approved reminder. <paramref name="buttons"/> are the quick-reply payloads, in the template's button order; the caller composes them.
    /// <paramref name="general"/>: from the platform's account (criterio 39), never a clinic's key; <paramref name="phoneOfClinic"/> fills {{telefono}}.
    /// Returns the message id and, when it came back, <c>contacts[0].wa_id</c> (TEL-1 criterios 21–22, measured 2026-10-25).</summary>
    public Task<(string Id, string? WaId)> SendReminder(string number,string phone,string name,string language,string hospital,string date,string time,CancellationToken ct=default,IReadOnlyList<string>? buttons=null,bool general=false,string? phoneOfClinic=null)
    {
        if(config["REMINDERS_SEND_ENABLED"]!="true")throw new ArgumentException("Recordatorios en pausa");
        var values=new List<(string,string)>{("hospital",hospital),("fecha",date),("hora",time)};
        if(phoneOfClinic is not null)values.Add(("telefono",phoneOfClinic));
        return SendTemplate(number,phone,name,language,values,ct,buttons,general);
    }
    /// <summary>D5 (D-2): a template send with named body parameters, without any gate of its own: the reminders, the inbox's outreach and the
    /// change notices each check theirs (REMINDERS_SEND_ENABLED, TEMPLATE_OUTREACH_ENABLED, ChangeNoticesEnabled) before calling it.</summary>
    public async Task<(string Id, string? WaId)> SendTemplate(string number,string phone,string name,string language,IReadOnlyList<(string Name,string Value)> parameters,CancellationToken ct=default,IReadOnlyList<string>? buttons=null,bool general=false)
    {
        using var req=Request(HttpMethod.Post,general,$"{number}/messages");
        var values=parameters.Select(p=>new{type="text",parameter_name=p.Name,text=p.Value}).ToList();
        var components=new List<object>{new{type="body",parameters=values}};
        components.AddRange((buttons??[]).Select((payload,i)=>new{type="button",sub_type="quick_reply",index=i.ToString(System.Globalization.CultureInfo.InvariantCulture),parameters=new[]{new{type="payload",payload}}}));
        req.Content=JsonContent.Create(new{messaging_product="whatsapp",to=Rules.WhatsAppTo(phone),type="template",template=new{name,language=new{code=language},components}});
        using var res=await http.SendAsync(req,ct);res.EnsureSuccessStatusCode();
        // A 2xx without a message id may still have been delivered: uncertain, like a 5xx, never retried.
        JsonElement sent;
        try { sent=await res.Content.ReadFromJsonAsync<JsonElement>(ct); } catch(JsonException) { throw new HttpRequestException("Kapso answered without a message id"); }
        var messageId=sent.ValueKind==JsonValueKind.Object&&sent.TryGetProperty("messages",out var messages)&&messages.ValueKind==JsonValueKind.Array&&messages.GetArrayLength()>0
            &&messages[0].ValueKind==JsonValueKind.Object&&messages[0].TryGetProperty("id",out var id)&&id.ValueKind==JsonValueKind.String&&id.GetString() is {Length:>0} value
            ?value:throw new HttpRequestException("Kapso answered without a message id");
        var waId=sent.TryGetProperty("contacts",out var contacts)&&contacts.ValueKind==JsonValueKind.Array&&contacts.GetArrayLength()>0&&contacts[0].ValueKind==JsonValueKind.Object
            &&contacts[0].TryGetProperty("wa_id",out var wa)&&wa.ValueKind==JsonValueKind.String&&wa.GetString() is {Length:>0} w?w:null;
        return (messageId,waId);
    }
    /// <summary>The general number's fixed replies (criterios 22–25): from the platform's number and key, gated like the reminders themselves.</summary>
    public async Task SendGeneral(string phone, string? body, object? interactive = null, CancellationToken ct = default)
    {
        if (config["REMINDERS_SEND_ENABLED"] != "true") throw new ArgumentException("Recordatorios en pausa");
        var payload = new Dictionary<string, object> { { "messaging_product", "whatsapp" }, { "to", Rules.WhatsAppTo(phone) }, { "type", interactive is null ? "text" : "interactive" } };
        payload[interactive is null ? "text" : "interactive"] = interactive ?? new { body };
        using var req = Request(HttpMethod.Post, true, $"{GeneralNumber()}/messages"); req.Content = JsonContent.Create(payload);
        using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode();
    }
    /// <summary>The platform's general number (criterio 39). Missing ⇒ «Cuenta general no configurada»; never a clinic's (criterio 40).</summary>
    public string GeneralNumber() => config["KAPSO_PLATFORM_PHONE_NUMBER_ID"] is { Length: > 0 } number ? number : throw new ArgumentException("Cuenta general no configurada");
    public string GeneralKey() => config["KAPSO_PLATFORM_API_KEY"] is { Length: > 0 } key ? key : throw new ArgumentException("Cuenta general no configurada");
    /// <summary>Marks the patient's message as read and shows «escribiendo…» until the next message is sent, or about 25 seconds.</summary>
    public async Task Typing(string number, string messageId, CancellationToken ct = default)
    {
        using var req = Request(HttpMethod.Post, $"{number}/messages"); req.Content = JsonContent.Create(new { messaging_product = "whatsapp", status = "read", message_id = messageId, typing_indicator = new { type = "text" } });
        using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode();
    }
    /// <summary>RCT-18: the agent's notice that it is an automatic assistant. On unless the installation says <c>AGENT_DISCLOSURE=off</c>, which only the
    /// tests that predate it use so their texts stay as written; AgentDisclosureTests and the evals run with it on.</summary>
    public bool DisclosesAgent => config["AGENT_DISCLOSURE"] != "off";
    public bool CanSend(bool manual) => config["SEND_ENABLED"] == "true" || (manual && config["KAPSO_MANUAL_SEND_ENABLED"] == "true");
    public void RequireSending(bool manual)
    {
        if (!CanSend(manual)) throw new ArgumentException(PausedReason(manual));
    }
    public static string PausedReason(bool manual) => manual ? "El envío manual está en pausa. Solicita a administración habilitarlo." : "El envío automático está desactivado.";
    public async Task<string> Upload(string number, Stream stream, string name, string contentType, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent(); content.Add(new StringContent("whatsapp"), "messaging_product");
        var file = new StreamContent(stream); file.Headers.ContentType = new MediaTypeHeaderValue(contentType); content.Add(file, "file", Path.GetFileName(name));
        using var req = Request(HttpMethod.Post, $"{number}/media"); req.Content = content;
        using var res = await http.SendAsync(req, ct); res.EnsureSuccessStatusCode(); return (await res.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetString()!;
    }
    /// <summary>The refusal of a file over WhatsApp's 20 MB, which a caller names (RXE-C: whatsapp.media_too_large).</summary>
    public const string TooLarge = "Archivo demasiado grande";
    public async Task<(byte[] Bytes, string Type)> Download(string mediaId, CancellationToken ct = default)
    {
        using var req = Request(HttpMethod.Get, Uri.EscapeDataString(mediaId));
        using var response = await http.SendAsync(req, ct); response.EnsureSuccessStatusCode(); var meta = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var uri = new Uri(meta.GetProperty("url").GetString()!);
        if (uri.Scheme != "https" || !(uri.Host == "api.kapso.ai" || uri.Host.EndsWith(".fbsbx.com", StringComparison.Ordinal) || uri.Host.EndsWith(".fbcdn.net", StringComparison.Ordinal))) throw new ArgumentException("Origen multimedia inválido");
        using var download = new HttpRequestMessage(HttpMethod.Get, uri);
        if (uri.Host == "api.kapso.ai") download.Headers.Add("X-API-Key", config["KAPSO_API_KEY"]);
        using var media = await http.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, ct); media.EnsureSuccessStatusCode();
        if (media.Content.Headers.ContentLength > 20 * 1024 * 1024) throw new ArgumentException(TooLarge);
        await using var source = await media.Content.ReadAsStreamAsync(ct); using var target = new MemoryStream(); var buffer = new byte[65536]; int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0) { if (target.Length + read > 20 * 1024 * 1024) throw new ArgumentException(TooLarge); await target.WriteAsync(buffer.AsMemory(0, read), ct); }
        var type = meta.TryGetProperty("mime_type", out var m) ? m.GetString()! : "application/octet-stream";
        return (target.ToArray(), type);
    }
    HttpRequestMessage Request(HttpMethod method, string path) => Request(method, false, path);
    HttpRequestMessage Request(HttpMethod method, bool general, string path) { var r = new HttpRequestMessage(method, "https://api.kapso.ai/meta/whatsapp/v24.0/" + path); r.Headers.Add("X-API-Key", general ? GeneralKey() : config["KAPSO_API_KEY"]); return r; }
}
/// <summary>D5 (D-2): one template of the closed catalogue. <see cref="Body"/> is the text versioned in integrations/kapso/templates/<see cref="File"/>,
/// used for the preview only when Meta does not list it yet.</summary>
public sealed record CatalogEntry(string Name, string Purpose, string[] Parameters, string File, string Body);
public static class TemplateCatalog
{
    public static readonly CatalogEntry Seguimiento = new("recepcion_seguimiento_v1", "Retomar conversación", ["hospital"], "seguimiento_v1.json",
        "Hola, te escribimos de *{{hospital}}* para dar seguimiento a tu mensaje. Responde aquí cuando puedas y seguimos la conversación.");
    public static readonly CatalogEntry Presupuesto = new("recepcion_presupuesto_listo_v1", "Presupuesto listo", ["hospital"], "presupuesto_listo_v1.json",
        "Hola, tu presupuesto de *{{hospital}}* está listo. Responde a este mensaje y te lo enviamos por aquí.");
    public static readonly CatalogEntry Novedad = new("recepcion_cita_novedad_v1", "Novedad de cita", ["hospital", "fecha", "hora"], "cita_novedad_v1.json",
        "Hola, hay una novedad sobre tu cita en *{{hospital}}* del {{fecha}} a las {{hora}}. Responde a este mensaje para coordinar.");
    public static readonly CatalogEntry Cancelada = new("recepcion_cita_cancelada_v1", "Cita cancelada por la clínica", ["hospital", "fecha", "hora"], "cita_cancelada_v1.json",
        "Hola, tu cita en *{{hospital}}* del {{fecha}} a las {{hora}} fue cancelada por la clínica. Responde a este mensaje para elegir otra fecha.");
    public static readonly CatalogEntry Movida = new("recepcion_cita_movida_v1", "Cita movida por la clínica", ["hospital", "fecha", "hora"], "cita_movida_v1.json",
        "Hola, tu cita en *{{hospital}}* cambió. Ahora es el {{fecha}} a las {{hora}}. Si no te queda bien, responde a este mensaje.");
    /// <summary>What a person may send from the inbox (RCT).</summary>
    public static readonly CatalogEntry[] Outreach = [Seguimiento, Presupuesto, Novedad];
    /// <summary>What the worker sends on a clinic's change (AVC).</summary>
    public static readonly CatalogEntry[] Notices = [Cancelada, Movida];
    public static readonly CatalogEntry[] All = [.. Outreach, .. Notices];
    /// <summary>The FOOTER every catalogue file carries (integrations/kapso/templates).</summary>
    public const string OptOut = "Si no deseas recibir estos mensajes, responde BAJA.";
}

