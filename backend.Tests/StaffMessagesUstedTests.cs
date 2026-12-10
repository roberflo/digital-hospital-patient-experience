using System.Text.RegularExpressions;
using Xunit;

/// <summary>D2-7 (glosario del mostrador, decidido por el consejo por delegación del dueño 2026-12-08): Recepción
/// habla de usted al personal. Defecto E de la reprueba de la ola 2d (2026-12-10): quedaban «Elige otro horario»,
/// «Confirma que el pago…», «Escribe entre 3 y 100 caracteres»… en los mensajes que el backend devuelve a la pantalla
/// (excepciones, títulos de problema, motivos y notas). Esta guarda lee cada literal del backend y rechaza las
/// formas de tú, salvo donde el destinatario es el paciente o el modelo, que deciden su propio trato.</summary>
public sealed class StaffMessagesUstedTests
{
    // Al paciente por WhatsApp o al modelo: su trato lo decide su propia spec (anti-criterio del glosario).
    static readonly string[] PatientOrModelFiles = ["AgentIntake.cs", "AgentGuard.cs", "GeneralNumber.cs", "AgentRuntime"];
    static readonly string[] PatientOrModelLiterals =
    [
        "No pude completar tu solicitud", // AgentWorker: al paciente.
        "Soy el asistente automático",    // ConversationService.Disclosure: al paciente.
        "Eres el asistente de recepción", // AssistantEndpoints: instrucciones al modelo.
        "Hola, ",                         // KapsoClient: plantillas al paciente.
    ];

    static readonly Regex Literal = new("\"((?:[^\"\\\\\\n]|\\\\.)*)\"");
    static readonly Regex Tu = new(@"\b(tu|tus|Tu|Tus|puedes|tienes|necesitas|quieres|Elige|elige|Selecciona|selecciona|Revisa|revisa|Vuelve|vuelve|Escribe|escribe|Conecta|Vincula|Pulsa|Comprueba|comprueba|Agrega|Inténtalo|inténtalo|Recarga|Actualiza|actualiza|Corrige|Pide|Usa|Indica|Configura|configura|Confirma|Consulta hasta|Guarda|Avisa|avisa|Reintenta|Intenta)\b");

    [Fact]
    public void Every_message_the_backend_hands_the_desk_speaks_usted()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "backend", "Program.cs"))) root = root.Parent;
        var backend = Path.Combine(root!.FullName, "backend");
        var found = new List<string>();
        foreach (var file in Directory.GetFiles(backend, "*.cs", SearchOption.AllDirectories).Order())
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            if (PatientOrModelFiles.Any(name => Path.GetFileName(file).StartsWith(name, StringComparison.Ordinal))) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                foreach (Match literal in Literal.Matches(lines[i]))
                {
                    var text = literal.Groups[1].Value;
                    if (PatientOrModelLiterals.Any(text.StartsWith)) continue;
                    if (Tu.IsMatch(text)) found.Add($"{Path.GetRelativePath(backend, file)}:{i + 1}: {text}");
                }
            }
        }
        Assert.Empty(found);
    }

    // The guard is not vacuous: it reads the files and sees a known staff message.
    [Fact]
    public void The_guard_reads_the_staff_messages_it_protects()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "backend", "Program.cs"))) root = root.Parent;
        Assert.Contains("Elija otro horario.", File.ReadAllText(Path.Combine(root!.FullName, "backend", "HospitalEndpoints.cs")));
        Assert.Matches(Tu, "Elige otro horario.");
    }
}
