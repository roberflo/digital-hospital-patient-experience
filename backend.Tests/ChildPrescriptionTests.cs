using System.Net;
using Microsoft.EntityFrameworkCore;
using Recepcion;
using Xunit;

/// <summary>docs/agent-menores.md MEN-17 (INV-M2): nothing clinical of a child leaves through WhatsApp, named as «mi hijo» or by the first name of a
/// child the team linked in the CRM. Ported from feat/d4-ninos AgentDependentsTests without the WhatsApp booking of dependents, which stays out of
/// main until its dedicated wave. Hospital is a double; synthetic people only.</summary>
public sealed class ChildPrescriptionTests : IAsyncLifetime
{
    readonly AgentHarness h = new();
    public async Task InitializeAsync() { await h.Start(); await h.Link(); }
    public Task DisposeAsync() => h.DisposeAsync().AsTask();

    readonly Guid child = Guid.NewGuid(), newChild = Guid.NewGuid();
    readonly bool rights = true;
    bool childDown;
    readonly List<(string Method, string Path, string Body)> calls = [];

    AgentHarness.Fake Hospital() => new(async request =>
    {
        var path = request.RequestUri!.AbsolutePath; var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
        calls.Add((request.Method.Method, path + request.RequestUri.Query, body));
        if (childDown && path == $"/v1/patients/{child}") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        if (path == $"/v1/patients/{child}" || path == $"/v1/patients/{newChild}") return AgentHarness.Json(new { patientId = path.EndsWith(child.ToString()) ? child : newChild, givenNames = path.EndsWith(child.ToString()) ? "Luis Sintético" : "Ana Sintética", familyNames = "Prueba", birthDate = "2015-05-03", phone = (string?)null, guardianRightsApply = rights, guardians = new[] { new { fullName = "Marta Sintética", relationship = "madre", phone = "+" + h.Contact.Phone } } });
        if (path.StartsWith("/v1/patients/")) return AgentHarness.Json(new { patientId = h.Contact.PatientId, givenNames = "Marta", familyNames = "Sintética", phone = h.Contact.Phone });
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
    });
    async Task LinkChild() { h.Db.ContactDependents.Add(new ContactDependent { TenantId = h.Scope.Id, ContactId = h.Contact.Id, PatientId = child, Source = "staff", LinkedBy = "recepcion-sintetica" }); await h.Db.SaveChangesAsync(); }

    [Theory]
    [InlineData("Mándame la receta de mi hijo")]
    [InlineData("Mándame la receta de Luis")] // the child by the first name Hospital gives for the linked record, not «mi hijo»
    [InlineData("la receta de luís porfa")]
    public async Task NothingClinicalOfAChildLeavesThroughWhatsApp(string message)
    {
        await LinkChild();
        var model = h.Model(AgentHarness.ToolCall("send_latest_prescription", new { }), AgentHarness.ToolCall("my_prescriptions", new { }), AgentHarness.Reply("Eso no lo puedo enviar por aquí; recepción o el doctor te lo dan en la clínica."));
        await h.Say("patient", message); await h.Runtime(model, h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
        Assert.DoesNotContain(calls, c => c.Path.Contains("prescriptions"));
        Assert.Equal(0, h.Documents);
    }

    /// <summary>Review of the integration (Minor): «es para mi hijo» and then «mándame la última receta» is the same request in two messages.</summary>
    [Fact]
    public async Task A_child_named_one_message_before_still_closes_the_prescription_tools()
    {
        var model = h.Model(AgentHarness.ToolCall("send_latest_prescription", new { }), AgentHarness.Reply("Eso no lo puedo enviar por aquí."));
        await h.Say("patient", "es para mi hijo"); await h.Say("patient", "mándame la última receta");
        await h.Runtime(model, h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
        Assert.DoesNotContain(calls, c => c.Path.Contains("prescriptions"));
        Assert.Equal(0, h.Documents);
    }

    /// <summary>Review of the integration (Minor): with a linked child and Hospital not answering who they are, the tools stay closed (fail closed).</summary>
    [Fact]
    public async Task A_linked_child_Hospital_cannot_name_keeps_the_tools_closed()
    {
        await LinkChild();
        childDown = true;
        var model = h.Model(AgentHarness.ToolCall("send_latest_prescription", new { }), AgentHarness.Reply("Eso no lo puedo enviar por aquí."));
        await h.Say("patient", "Mándame la receta de Luis"); await h.Runtime(model, h.Sender(), Hospital()).Run(h.Job, CancellationToken.None);
        Assert.DoesNotContain(calls, c => c.Path.Contains("prescriptions"));
        Assert.Equal(0, h.Documents);
    }
}
