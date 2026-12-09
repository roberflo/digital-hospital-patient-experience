using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Recepcion;
using Recepcion.Integrations;
using Xunit;

/// <summary>D5 RCT-18 (OQ-D5-5): the agent's first message of each session says it is an automatic assistant and how to reach a person.</summary>
public sealed class AgentDisclosureTests : IAsyncLifetime
{
    readonly AgentHarness h = new AgentHarness().Disclosing();
    public Task InitializeAsync() => h.Start(message: "MENU");
    public Task DisposeAsync() => h.DisposeAsync().AsTask();
    static readonly AgentHarness.Fake NoModel = new(_ => throw new InvalidOperationException("The model must not be consulted"));
    const string Notice = "Soy el asistente automático de *Hospital Sintético*. Escribe PERSONA para hablar con alguien.";
    async Task<string> Turn(string? text = null)
    {
        if (text is not null) await h.Say("patient", text);
        await h.Runtime(NoModel, h.Sender()).Run(h.Job, CancellationToken.None); return h.Sent[^1];
    }
    ConversationService Service(AgentHarness.Fake sender, Dictionary<string, string?>? extra = null) => new(h.Db, h.Scope, new KapsoClient(new HttpClient(sender), h.Config(extra)));

    [Fact]
    public async Task The_first_reply_of_a_session_starts_with_the_notice_and_the_next_does_not()
    {
        Assert.StartsWith(Notice + "\n\nClaro, aquí sigo.", await Turn());
        Assert.StartsWith("Claro, aquí sigo.", await Turn("MENU"));
        Assert.Single(h.Sent, x => x.Contains("asistente automático"));
    }

    [Fact]
    public async Task A_session_more_than_a_day_after_the_agents_last_message_gets_it_again()
    {
        await h.Say("agent", "Respuesta de ayer.", DateTimeOffset.UtcNow.AddHours(-25));
        Assert.StartsWith(Notice + "\n\n", await Turn("MENU"));
    }

    [Fact]
    public async Task The_reply_to_a_patient_answering_an_inbox_template_carries_it()
    {
        h.Db.Messages.Add(new Message { TenantId = h.Scope.Id, ConversationId = h.Conversation.Id, Sender = "human", Type = "template", Body = "Hola, te escribimos de *Hospital Sintético*…", Status = "read", RequestKey = "rct-" + Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow.AddHours(-2) });
        await h.Db.SaveChangesAsync();
        Assert.StartsWith(Notice + "\n\n", await Turn("MENU"));
    }

    [Fact]
    public async Task The_same_send_again_is_the_same_message_not_a_reused_key()
    {
        var sender = h.Sender(); var svc = Service(sender);
        var first = await svc.Send(h.Conversation.Id, "Hola, ¿en qué te ayudo?", "agent", "agent:rct18-replay");
        var again = await svc.Send(h.Conversation.Id, "Hola, ¿en qué te ayudo?", "agent", "agent:rct18-replay");
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(Notice + "\n\nHola, ¿en qué te ayudo?", again.Body);
        Assert.Equal(1, sender.Calls);
    }

    [Theory]
    [InlineData("persona")]
    [InlineData("  Persona ")]
    [InlineData("PERSONA")]
    public async Task Writing_persona_in_any_case_hands_off(string text)
    {
        await Turn(); // the notice
        await Turn(text);
        var conv = await h.Fresh();
        Assert.Equal("human", conv.Status);
        Assert.True(await h.Db.Activities.AnyAsync(a => a.ConversationId == h.Conversation.Id && a.Kind == "handoff"));
    }

    [Fact]
    public async Task A_body_that_would_lose_its_buttons_gets_the_notice_as_its_own_message_first()
    {
        var sender = h.Sender(); var svc = Service(sender);
        var body = new string('x', Choices.MaxBody - 10);
        var sent = await svc.Send(h.Conversation.Id, body, "agent", "agent:rct18-long", choices: new([new("MENU", "Seguir aquí")]));
        Assert.Equal(body, sent.Body);
        Assert.Equal([Notice, body], h.Sent);
        Assert.Single(h.Interactive); // the buttons went with the body
        Assert.Equal(Notice, (await h.Db.Messages.AsNoTracking().SingleAsync(m => m.RequestKey == "agent:rct18-long:aviso")).Body);
        // and the same send again is still the same message
        Assert.Equal(sent.Id, (await svc.Send(h.Conversation.Id, body, "agent", "agent:rct18-long", choices: new([new("MENU", "Seguir aquí")]))).Id);
    }

    [Fact]
    public async Task People_and_the_system_never_get_it()
    {
        var sender = h.Sender(); var svc = Service(sender, new() { ["KAPSO_MANUAL_SEND_ENABLED"] = "true" });
        Assert.Equal("Hola, le escribe recepción", (await svc.Send(h.Conversation.Id, "Hola, le escribe recepción", "human", "rct18-human")).Body);
        Assert.Equal("Aviso del sistema", (await svc.Send(h.Conversation.Id, "Aviso del sistema", "system", "rct18-system")).Body);
    }

    [Fact]
    public async Task A_reminders_only_hospital_never_gets_it()
    {
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); tenant.Mode = "reminders"; await h.Db.SaveChangesAsync();
        Assert.Equal("Hola", (await Service(h.Sender()).Send(h.Conversation.Id, "Hola", "agent", "agent:rct18-general")).Body);
    }

    // ---------------- Review of round 1 (Important): the notice in a handoff ----------------
    const string Automatic = "Soy el asistente automático de *Hospital Sintético*.";
    /// <summary>With the notice on, as in production: in an emergency the first thing the patient reads is the number. The notice still says the
    /// message is automatic, after it and without «Escribe PERSONA», which would be the wrong instruction and does nothing once handed off.</summary>
    [Theory]
    [InlineData("Me duele el pecho")]                   // MR-35
    public async Task An_emergency_leads_with_the_number_and_never_asks_to_write_PERSONA(string message)
    {
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); tenant.EmergencyPhone = "2200 0000"; await h.Db.SaveChangesAsync();

        var reply = await Turn(message);

        Assert.StartsWith("Si es una emergencia, llama ya al *2200 0000*", Assert.Single(h.Sent));
        Assert.EndsWith("\n\n" + Automatic, reply);
        Assert.DoesNotContain("PERSONA", reply);
        Assert.Equal("human", (await h.Fresh()).Status);
    }

    [Fact]
    public async Task A_handoff_as_the_first_message_says_who_answers_and_then_that_it_is_automatic()
    {
        var reply = await Turn("quiero hablar con una persona");

        Assert.StartsWith("Le pasé tu consulta al equipo del hospital.", Assert.Single(h.Sent));
        Assert.EndsWith("\n\n" + Automatic, reply);
        Assert.DoesNotContain("PERSONA", reply);
    }

    /// <summary>Review of the integration (Important): the notice never comes in front of a message that tells the patient what to do in an
    /// emergency, whatever sent it. It goes after, without «Escribe PERSONA»; if it would cost the message its buttons, it does not go.</summary>
    [Theory]
    [InlineData("Hay espacio el *lunes 3 de mayo*.\n\nSi es una emergencia y no puedes esperar, toca *Emergencia*.")] // the line, no number
    [InlineData("Para urgencias, llama al *2200 0000*.")]                                                              // the number, no line
    public async Task A_message_that_names_the_emergency_never_has_the_notice_in_front(string body)
    {
        var tenant = await h.Db.Tenants.SingleAsync(t => t.Id == h.Scope.Id); tenant.EmergencyPhone = "2200 0000"; await h.Db.SaveChangesAsync();
        var svc = Service(h.Sender());

        var sent = await svc.Send(h.Conversation.Id, body, "agent", "agent:rct18-urgent");

        Assert.Equal(body + "\n\n" + Automatic, sent.Body);
        Assert.Equal([body + "\n\n" + Automatic], h.Sent);
        Assert.Equal(sent.Id, (await svc.Send(h.Conversation.Id, body, "agent", "agent:rct18-urgent")).Id); // a replay is the same message
    }

    [Fact]
    public async Task An_emergency_message_that_would_lose_its_buttons_goes_without_the_notice()
    {
        var body = "Si es una emergencia, llama al *2200 0000*." + new string('x', Choices.MaxBody - 50);

        var sent = await Service(h.Sender()).Send(h.Conversation.Id, body, "agent", "agent:rct18-urgent-long", choices: new([new("MENU", "Seguir aquí")]));

        Assert.Equal(body, sent.Body);
        Assert.Equal([body], h.Sent);
        Assert.Single(h.Interactive);
    }

    /// <summary>«Escribe PERSONA» is what the notice says: the word with a period or an exclamation is still the word.</summary>
    [Theory]
    [InlineData("persona.")]
    [InlineData("Persona!")]
    public async Task The_word_with_punctuation_hands_off_too(string text)
    {
        await Turn();
        await Turn(text);
        Assert.Equal("human", (await h.Fresh()).Status);
    }
}
