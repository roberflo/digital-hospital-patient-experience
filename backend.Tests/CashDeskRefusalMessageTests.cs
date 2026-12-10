using System.Net;
using System.Text.RegularExpressions;
using Recepcion.Integrations;
using Xunit;

/// <summary>CCJ-9 / defecto 13: Hospital's cash-desk refusals reach the person in their own words,
/// not as «revise la conexión desde Mi hospital» (a network problem that does not exist).
/// Defecto 21 / D2-7: and in «usted», like Hospital («Su caja de hoy…»).</summary>
public sealed class CashDeskRefusalMessageTests
{
    [Theory]
    [InlineData("commercial.cash_drawer_closed", "Su caja de hoy está cerrada. Otra persona o el Administrador puede cobrar. No se registró ningún pago.")]
    [InlineData("commercial.invalid_payment_method", "Elija el método de pago")]
    [InlineData("commercial.payment_reference_required", "escriba la referencia del pago")]
    public void A_cash_desk_refusal_is_said_in_its_own_words(string code, string expected)
    {
        var message = new HospitalIntegrationException(code, HttpStatusCode.Conflict).DisplayMessage;

        Assert.Contains(expected, message);
        Assert.DoesNotContain("revise la conexión", message, StringComparison.OrdinalIgnoreCase);
    }

    // Defecto 21 / D2-7: every message Hospital's refusals turn into for the desk speaks «usted», never «tú».
    static readonly Regex Tu = new(@"\b(Tu|tu|tus|Tus|Elige|elige|Revisa|revisa|Vuelve|vuelve|Actualiza|Comprueba|Corrige|Pide|pide|Recarga|recarga|Consulta al|escribe|Inténtalo|inténtalo|vincúlalo|puedes|tienes)\b");

    [Theory]
    [InlineData("commercial.quote_changed")]
    [InlineData("commercial.customer_link_conflict")]
    [InlineData("commercial.service_unavailable")]
    [InlineData("commercial.idempotency_conflict")]
    [InlineData("commercial.invalid_purchase")]
    [InlineData("commercial.cash_drawer_closed")]
    [InlineData("commercial.invalid_payment_method")]
    [InlineData("commercial.payment_reference_required")]
    [InlineData("hospital.customer_identity_mismatch")]
    [InlineData("hospital.not_configured")]
    [InlineData("hospital.credentials_missing")]
    [InlineData("hospital.not_guardian")]
    [InlineData("hospital.patient_is_minor")]
    [InlineData("hospital.patient_phone_mismatch")]
    [InlineData("hospital.user_forbidden")]
    [InlineData("hospital.user_session_expiring")]
    [InlineData("hospital.user_token_rejected")]
    [InlineData("hospital.http_403")]
    [InlineData("hospital.http_404")]
    [InlineData("scheduling.idempotency_key_reused")]
    [InlineData("hospital.http_409")]
    [InlineData("hospital.timeout")]
    [InlineData("documents.attachment_media_type_unsupported")]
    [InlineData("documents.attachment_file_too_large")]
    [InlineData("documents.attachment_file_empty")]
    [InlineData("documents.attachment_category_unknown")]
    [InlineData("documents.attachment_filename_required")]
    [InlineData("documents.attachment_caller_kind_not_supported")]
    [InlineData("hospital.attachment_conflict")]
    [InlineData("whatsapp.media_unavailable")]
    [InlineData("hospital.patient_not_found")]
    [InlineData("hospital.unavailable")]
    [InlineData("hospital.attachment_unconfirmed")]
    [InlineData("any.other_code")]
    public void Every_refusal_speaks_usted_to_the_desk(string code)
    {
        var message = new HospitalIntegrationException(code, HttpStatusCode.Conflict).DisplayMessage;

        Assert.DoesNotMatch(Tu, message);
    }
}
