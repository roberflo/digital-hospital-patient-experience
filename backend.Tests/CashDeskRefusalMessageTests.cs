using System.Net;
using Recepcion.Integrations;
using Xunit;

/// <summary>CCJ-9 / defecto 13: Hospital's cash-desk refusals reach the person in their own words,
/// not as «revisa la conexión desde Mi hospital» (a network problem that does not exist).</summary>
public sealed class CashDeskRefusalMessageTests
{
    [Theory]
    [InlineData("commercial.cash_drawer_closed", "Tu caja de hoy está cerrada. Otra persona o el Administrador puede cobrar. No se registró ningún pago.")]
    [InlineData("commercial.invalid_payment_method", "Elige el método de pago")]
    [InlineData("commercial.payment_reference_required", "escribe la referencia del pago")]
    public void A_cash_desk_refusal_is_said_in_its_own_words(string code, string expected)
    {
        var message = new HospitalIntegrationException(code, HttpStatusCode.Conflict).DisplayMessage;

        Assert.Contains(expected, message);
        Assert.DoesNotContain("Revisa la conexión", message);
    }
}
