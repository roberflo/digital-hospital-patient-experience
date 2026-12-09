using Recepcion;
using Xunit;
using static Recepcion.AgentGuard;

/// <summary>SRV-15 (D5 ronda B): <see cref="AgentGuard.Triage"/> is the one place that decides between the urgent handoff, a person for a minor
/// and the model, in a fixed order: alarm, named emergency or SRV-14 dental sign &gt; a «sí» to the open «¿Es una emergencia?» &gt; a minor &gt; the model.
/// Every Important of rounds 1–5 about that order is a row; «ronda N» is the section of d5-recontacto.plan.md where it was fixed.</summary>
public sealed class AgentTriageTests
{
    [Theory]
    // Ronda 3 (§7.2): a «sí» to the question that names a child is the emergency, never SRV-13.
    [InlineData("ronda 3: «Sí, es mi niña»", true, Route.Urgent, "Sí, es mi niña")]
    [InlineData("ronda 3: «sí, es mi hijo de 5 años»", true, Route.Urgent, "sí, es mi hijo de 5 años")]
    // Ronda 4 (§7.3): the «sí» anywhere, a closing «si», and the answer split over two messages.
    [InlineData("ronda 4: «sí» no al inicio", true, Route.Urgent, "Es mi niña, sí")]
    [InlineData("ronda 4: «sí» a mitad de frase", true, Route.Urgent, "mi hijo de 3 años sí está muy mal")]
    [InlineData("ronda 4: «si» al final", true, Route.Urgent, "es mi nena si")]
    [InlineData("ronda 4: «Sí» + «es mi niña» partido", true, Route.Urgent, "Sí", "es mi niña")]
    [InlineData("ronda 4: «si» + «mi bebé tiene 2 meses» partido", true, Route.Urgent, "si", "mi bebé tiene 2 meses")]
    // Ronda 5 y salida C (consejo d5): with the question open a minor without a «sí» is a doubt between an emergency and a minor: the urgent handoff
    // with the number, never the model («su propio WhatsApp»).
    [InlineData("ronda 5 / salida C: «No, cita para mi hijo» con la pregunta abierta", true, Route.Urgent, "No, quiero una cita para mi hijo de 6 años")]
    [InlineData("ronda 5 / salida C: «es para mi niña» con la pregunta abierta", true, Route.Urgent, "es para mi niña")]
    [InlineData("ronda 5: «para mi hijo» + «de 6 años» partido", false, Route.Minor, "una cita para mi hijo", "de 6 años")]
    [InlineData("ronda 5 / salida C: negación y menor", true, Route.Urgent, "no es una emergencia, es para mi hijo de 6 años")]
    // Salida C: with the question open, anything but a plain «no» or a tap goes to a person, urgent: never the model.
    [InlineData("salida C: otra cosa con la pregunta abierta", true, Route.Urgent, "el martes en la tarde")]
    [InlineData("salida C: «no» con algo más", true, Route.Urgent, "No, ¿qué hay mañana?")]
    [InlineData("salida C: dolor sin «sí» (AgentPersonChoiceTests)", true, Route.Urgent, "Me duele muchísimo, no aguanto")]
    [InlineData("salida C: «no» + texto partido", true, Route.Urgent, "No", "pero me duele mucho")]
    [InlineData("salida C: «no» + menor partido", true, Route.Urgent, "No", "es para mi hijo de 6 años")]
    [InlineData("salida C: pregunta cerrada, otra cosa", false, Route.Model, "el martes en la tarde")]
    [InlineData("salida C: «no» + «no» partido", true, Route.Model, "no", "No.")]
    [InlineData("ronda 1: menor con la pregunta cerrada", false, Route.Minor, "Quiero cita con el dentista para mi hijo de 7 años")]
    // SRV-14 and MR-35 win over the minor, with or without the question.
    [InlineData("SRV-14: diente por un golpe de un menor", false, Route.Urgent, "a mi hijo de 7 años se le salió un diente por un golpe")]
    [InlineData("MR-35: menor con señal de alarma", false, Route.Urgent, "mi niña no puede respirar")]
    [InlineData("MR-35: menor y señal en mensajes distintos", false, Route.Urgent, "una cita para mi hijo de 4 años", "me duele el pecho")]
    [InlineData("MR-35: señal partida", false, Route.Urgent, "me duele", "el pecho")]
    [InlineData("MR-35: la negación de un mensaje no tapa la señal de otro", false, Route.Urgent, "no tengo fiebre", "no puedo respirar")]
    [InlineData("emergencia nombrada", false, Route.Urgent, "es una emergencia")]
    // Adults, a closed question, negations and taps go to the model.
    [InlineData("ronda 1: adulto «mi hijo de 25 años»", false, Route.Model, "una cita para mi hijo de 25 años")]
    [InlineData("ronda 1: adulto «mi papá»", false, Route.Model, "una cita para mi papá")]
    [InlineData("«sí» con la pregunta cerrada", false, Route.Model, "Sí")]
    [InlineData("«no» puro", true, Route.Model, "No")]
    [InlineData("«no es una emergencia»", true, Route.Model, "no, no es una emergencia")]
    [InlineData("negación de señal", false, Route.Model, "no me duele el pecho")]
    [InlineData("toque CITA", false, Route.Model, "CITA 2026-12-10T09:00:00-06:00 3f2504e0-4f89-11d3-9a0c-0305e82c3301 30 Dra. Sintética")]
    [InlineData("toque CITA con la pregunta abierta", true, Route.Model, "CITA 2026-12-10T09:00:00-06:00 3f2504e0-4f89-11d3-9a0c-0305e82c3301 30 Dra. Sintética")]
    [InlineData("toque CONFIRMAR", false, Route.Model, "CONFIRMAR 3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("toque CONFIRMAR con la pregunta abierta", true, Route.Model, "CONFIRMAR 3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("toque «No es emergencia» con la pregunta abierta", true, Route.Model, "no")]
    // Asumidas, pendientes del dueño (OQ-D5-8): with the question open neither is a plain «no», so both are urgent (salida C).
    [InlineData("asumida, pendiente del dueño: «mi bebe si esta muy mal»", true, Route.Urgent, "mi bebe si esta muy mal")]
    [InlineData("asumida, pendiente del dueño: «No, mañana si»", true, Route.Urgent, "No, mañana si")]
    public void TriageTable(string why, bool emergencyOpen, Route expected, params string[] turn) => Assert.True(expected == Triage(turn, emergencyOpen), why);

    /// <summary>The «Emergencia: …» of the emergency-contact field is not an emergency while the form asks for it.</summary>
    [Fact]
    public void The_emergency_contact_field_is_not_an_emergency() => Assert.Equal(Route.Model, Triage(["Emergencia: Ana Sintética 7000 0000"], false, registering: true));

    /// <summary>EVD-5: the tool error for a request on behalf of someone else never tells a minor to write from their own WhatsApp.</summary>
    [Fact]
    public void The_tool_error_for_a_minor_speaks_to_the_guardian()
    {
        Assert.DoesNotContain("propio WhatsApp", OtherError(Route.Minor));
        Assert.Contains("tutor", OtherError(Route.Minor));
        Assert.Contains("propio WhatsApp", OtherError(Route.Model));
    }
}
