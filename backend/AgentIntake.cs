using System.Text.RegularExpressions;
namespace Recepcion;

/// <summary>The registration form a new client fills in one answer at a time, with no model (docs/reception-agent.md).
/// It only reads what was written: an answer that does not fit is asked again, never completed or guessed.</summary>
/// <remarks>Guardian mode (docs/agent-menores.md MEN-7, MEN-8): the names and the date are the child's; the writer gives their own name and
/// relationship, and the emergency contact is the writer unless they say otherwise. The writer's phone is the conversation's, never asked.</remarks>
public sealed partial record Intake(int Step, string? GivenNames = null, string? FamilyNames = null, string? BirthDate = null, string? Sex = null, string? EmergencyName = null, string? EmergencyRelationship = null, string? EmergencyPhone = null, string? Slot = null,
    bool Guardian = false, string? GuardianName = null, string? GuardianRelationship = null, bool? EmergencySelf = null)
{
    public const int Steps = 7;
    /// <summary>The questions of guardian mode about the writer: their name, their relationship, whether they are the emergency contact.</summary>
    public const int GuardianNameStep = 21, GuardianRelationshipStep = 22, EmergencySelfStep = 23;
    public bool Complete => Step > Steps && Step < GuardianNameStep;
    /// <summary>A minor's date in the writer's own form (OQ-M-6): a minor does not register themselves, nor become their own guardian.
    /// Reception handles it in person, and nothing written is kept.</summary>
    public bool Minor => Step == -1;
    /// <summary>The writer is not the child's mother, father or legal guardian (OQ-CM-8): only they are written into the record as guardian.
    /// Reception handles it in person, and nothing written is kept.</summary>
    public bool NotGuardian => Step == -3;
    /// <summary>An adult's date in the form for a child: an adult registers from their own phone (terceros adultos, criterio 19).</summary>
    public bool Adult => Step == -2;
    /// <summary>The child's first name, as the guardian-mode questions say it.</summary>
    public string Child => GivenNames?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "el niño o la niña";
    /// <summary>The question asked now is about the emergency contact: «Emergencia: …» in the answer labels that field, it is not an emergency.</summary>
    public bool AsksEmergencyContact => Step is 5 or 6 or 7;
    static readonly string[] Months = ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    public static (Intake State, string Prompt, Choices? Choices) Start() => Ask(new Intake(1), "Con gusto. Para darte cita necesito registrarte: son 7 datos cortos.\n\n");

    /// <summary>Starts for someone who tapped a free hour first. The tap is kept as it came, as working state of the form: it is not one of the
    /// patient's seven data and nothing is reserved with it.</summary>
    /// <summary>«Otro niño o niña» (MEN-12): the form straight in guardian mode, with the hour tapped if there was one.</summary>
    public static (Intake State, string Prompt, Choices? Choices) StartChild(string? slot = null) => Ask(new Intake(1, Slot: slot, Guardian: true), "Con gusto. Para registrar al niño o la niña necesito unos datos cortos.\n\n");
    public static (Intake State, string Prompt, Choices? Choices) Start(string slot, string when) => Ask(new Intake(1, Slot: slot), $"Para apartar el *{when}* necesito registrarte: son 7 datos cortos.\n\n");

    /// <summary>Starts with what the patient already said, wherever it sits in the form, so it is not asked again. Each known answer goes through
    /// the same reading as a typed one: what fits is kept, what is missing or does not fit is asked, in the form's order.
    /// Nothing after the birth date is read until that date says this is an adult: a minor's data is not held.</summary>
    public static (Intake State, string Prompt, Choices? Choices) Start(DateOnly today, params string?[] known) => Start(today, false, known);
    /// <param name="child">The writer said the registration is for their child: the form starts in guardian mode.</param>
    public static (Intake State, string Prompt, Choices? Choices) Start(DateOnly today, bool child, params string?[] known)
    {
        var state = new Intake(1, Guardian: child);
        // For a child only the child's four data are read: the emergency contact the model names is asked after the writer's own name.
        for (var i = 0; i < known.Length && i < (child ? 4 : Steps); i++)
        {
            if (i > 2 && state.BirthDate is null) break;
            if (string.IsNullOrWhiteSpace(known[i])) continue;
            var asked = state with { Step = i + 1 }; var read = asked.Answer(known[i]!, today).State;
            if (read.Minor || read.Adult) return (read, "", null);
            if (read != asked) state = read; // a rejected answer comes back as the same record: nothing of it is kept
        }
        state = state.Next(); var left = state.Data().Count(x => x is null);
        if (child) return left == Steps ? StartChild() : Ask(state);
        return left == Steps ? Start() : Ask(state, $"Ya tengo parte de tus datos; {(left == 1 ? "me falta uno" : $"me faltan {left}")}.\n\n");
    }
    string?[] Data() => [GivenNames, FamilyNames, BirthDate, Sex, EmergencyName, EmergencyRelationship, EmergencyPhone];
    /// <summary>The first datum still missing is the one asked next; with none missing the form is complete.</summary>
    Intake Next()
    {
        if (!Guardian) return this with { Step = Array.IndexOf(Data(), null) is >= 0 and var i ? i + 1 : Steps + 1 };
        (object? Value, int Step)[] order = [(GivenNames, 1), (FamilyNames, 2), (BirthDate, 3), (Sex, 4), (GuardianName, GuardianNameStep), (GuardianRelationship, GuardianRelationshipStep), (EmergencySelf, EmergencySelfStep)];
        if (EmergencySelf == false) order = [.. order, (EmergencyName, 5), (EmergencyRelationship, 6), (EmergencyPhone, 7)];
        return this with { Step = order.FirstOrDefault(x => x.Value is null) is { Step: > 0 } missing ? missing.Step : Steps + 1 };
    }

    public (Intake State, string Prompt, Choices? Choices) Answer(string text, DateOnly today)
    {
        var value = text.Trim();
        switch (Step)
        {
            case 1:
                value = LeadIn().Replace(value, "").Trim();
                if (!Name().IsMatch(value)) return Ask(this, Guardian ? "No pude leer sus nombres.\n\n" : "No pude leer tus nombres.\n\n");
                // The whole name at once: it is said back, and the patient says which words are the surnames.
                // «Juan Carlos Pérez» and «Roberto Flores Sintético» have the same shape, so that is never guessed.
                if (value.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: >= 3 } words && FamilyNames is null)
                    return (this with { Step = 2, GivenNames = string.Join(' ', words) }, $"Entonces {(Guardian ? "su" : "tu")} nombre completo es *{string.Join(' ', words)}*.\n\n¿Cuáles son {(Guardian ? "sus" : "tus")} apellidos?",
                        // A reply button shows 20 characters: longer surnames are typed, never tapped cut short.
                        string.Join(' ', words[^2..]).Length <= 20 ? new Choices([new("apellidos2", string.Join(' ', words[^2..])), new("apellidos1", words[^1])]) : null);
                return Ask((this with { GivenNames = value }).Next(), Guardian ? "" : $"Gracias, {value.Split(' ')[0]}.\n\n");
            case 2:
                if (!Name().IsMatch(value)) return Ask(this, Guardian ? "No pude leer sus apellidos.\n\n" : "No pude leer tus apellidos.\n\n");
                // Surnames already written together with the names are not kept twice.
                var given = GivenNames is { } all && all.Length > value.Length + 1 && all.EndsWith(" " + value, StringComparison.CurrentCultureIgnoreCase) ? all[..^(value.Length + 1)].Trim() : GivenNames;
                return Ask((this with { GivenNames = given, FamilyNames = value }).Next());
            case 3:
                if (Date(value) is not { } born || born > today || born < today.AddYears(-120)) return Ask(this, "No pude leer esa fecha.\n\n");
                // Said back in words: «03/04/1990» is two different days depending on who reads it.
                var minor = born > today.AddYears(-18); var said = $"*{born.Day} de {Months[born.Month - 1]} de {born.Year}*";
                // In guardian mode an adult's date ends the form. In the writer's own form the date is the writer's: a minor's ends it (OQ-M-6),
                // never asking whether they are «su tutor», which a minor writing about themselves would answer for themselves.
                if (Guardian) return minor ? Ask((this with { BirthDate = born.ToString("yyyy-MM-dd") }).Next(), $"Entonces nació el {said}.\n\n") : (new Intake(-2), "", null);
                return minor ? (new Intake(-1), "", null) : Ask((this with { BirthDate = born.ToString("yyyy-MM-dd") }).Next(), $"Entonces tu fecha de nacimiento es el {said}.\n\n");
            case 4:
                var sex = SexOf(value);
                return sex is null ? Ask(this, "Necesito una de las dos opciones.\n\n") : Ask((this with { Sex = sex }).Next());
            case 5: return Name().IsMatch(value) ? Ask((this with { EmergencyName = value }).Next()) : Ask(this, "No pude leer ese nombre.\n\n");
            case 6: return Name().IsMatch(value) && value.Length <= 60 ? Ask((this with { EmergencyRelationship = value }).Next()) : Ask(this, "No pude leer el parentesco.\n\n");
            case 7:
                try { return Ask((this with { EmergencyPhone = Rules.TypedPhone(value) }).Next()); }
                catch (ArgumentException) { return Ask(this, "Ese teléfono no parece completo.\n\n"); }
            case GuardianNameStep: return Name().IsMatch(LeadIn().Replace(value, "").Trim()) && LeadIn().Replace(value, "").Trim().Contains(' ') ? Ask((this with { GuardianName = LeadIn().Replace(value, "").Trim() }).Next()) : Ask(this, "Necesito tu nombre y apellido.\n\n");
            case GuardianRelationshipStep:
                if (!Name().IsMatch(value) || value.Length > 60) return Ask(this, "No pude leer el parentesco.\n\n");
                // OQ-CM-8: Hospital writes this as the child's legal guardian. A grandmother, an uncle or a neighbour is not one: reception sees it.
                return Kin(value) is { } kin ? Ask((this with { GuardianRelationship = kin }).Next()) : (new Intake(-3), "", null);
            case EmergencySelfStep:
                if (value.Equals("yo", StringComparison.OrdinalIgnoreCase) || Yes(value)) return Ask((this with { EmergencySelf = true }).Next());
                return value.Equals("otra", StringComparison.OrdinalIgnoreCase) || value.Equals("otra persona", StringComparison.OrdinalIgnoreCase) || No(value) ? Ask((this with { EmergencySelf = false }).Next()) : Ask(this, "Necesito una de las dos opciones.\n\n");
            default: return (this, "", null);
        }
    }

    static bool Yes(string value) => value.Trim().ToLowerInvariant() is "sí" or "si" or "sí, yo" or "si, yo";
    static bool No(string value) => value.Trim().ToLowerInvariant() is "no";
    /// <summary>The relationships a guardian is written into Hospital with. Anything else is not guessed into one of them.</summary>
    static string? Kin(string value) => Regex.Replace(Regex.Replace(AgentMemory.Fold(value), @"\s+", " ").Trim(), "^(soy )?(su )?", "") switch
    {
        "madre" or "mama" or "mami" => "madre", "padre" or "papa" or "papi" => "padre", "tutor" or "tutora" or "tutor legal" or "tutora legal" => "tutor legal", _ => null,
    };
    static string? SexOf(string value) => value.Trim().ToLowerInvariant() switch { "femenino" or "f" or "mujer" or "female" => "female", "masculino" or "m" or "hombre" or "male" => "male", _ => null };

    /// <summary>Whether the patient wrote <paramref name="value"/> for the datum <paramref name="field"/> (0–6, the form's order) in one of
    /// <paramref name="said"/>, the patient's messages of the conversation in progress (docs/agent-evidence.md). Compared by what the datum is,
    /// never approximately: names word by word without accents or case, the date as the form reads it, the phone as its digits.
    /// Two different valid birth dates written mean neither is taken. The sex never counts as written: «mi mujer Ana» is someone else's,
    /// so the sex of the document is always tapped on the form's two buttons (EV-8, owner's decision of 2026-10-23).</summary>
    public static bool Wrote(int field, string value, IReadOnlyCollection<string> said, DateOnly today)
    {
        switch (field)
        {
            case 2: return Date(value) is { } date && said.SelectMany(Dates).Where(d => d <= today && d >= today.AddYears(-120)).Distinct().SequenceEqual([date]);
            case 3: return false;
            case 6: return Phone(value) is { } phone && said.SelectMany(s => PhoneRun().Matches(s)).Any(run => Phone(run.Value) == phone);
            default: var written = said.SelectMany(Words).ToHashSet(); return Words(value) is { Length: > 0 } words && words.All(written.Contains);
        }
    }
    static string[] Words(string text) => AgentMemory.Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    static string? Phone(string text) { try { return Rules.Phone(text); } catch (ArgumentException) { return null; } }
    /// <summary>Every date in the text, by each of the form's four readings: <see cref="Date"/> stops at the first.</summary>
    static IEnumerable<DateOnly> Dates(string text)
    {
        static int N(Match m, int group) => int.Parse(m.Groups[group].Value);
        return Iso().Matches(text).Select(m => Valid(N(m, 1), N(m, 2), N(m, 3)))
            .Concat(Numeric().Matches(text).Select(m => Valid(N(m, 3), N(m, 2), N(m, 1))))
            .Concat(Worded().Matches(text).Select(m => Month(m.Groups[2].Value) is { } month ? Valid(N(m, 3), month, N(m, 1)) : null))
            .Concat(MonthFirst().Matches(text).Select(m => Month(m.Groups[1].Value) is { } month ? Valid(N(m, 3), month, N(m, 2)) : null))
            .OfType<DateOnly>();
    }
    static DateOnly? Valid(int year, int month, int day) => year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateOnly(year, month, day) : null;

    static (Intake State, string Prompt, Choices? Choices) Ask(Intake state, string lead = "") => state.Guardian ? AskForChild(state, lead) : state.Step switch
    {
        1 => (state, lead + "¿Cuál es tu nombre?\n" + (state.FamilyNames is null ? "Solo nombres; los apellidos te los pido enseguida." : "Solo nombres, sin apellidos."), null),
        2 => (state, lead + "¿Y tus apellidos?", null),
        3 => (state, lead + "¿Cuál es tu fecha de nacimiento?\nPor ejemplo: 12/03/1990", null),
        4 => (state, lead + "¿Qué sexo aparece en tu documento de identidad?\nEs un dato que pide el hospital para registrarte.", new Choices([new("f", "Femenino"), new("m", "Masculino")])),
        5 => (state, lead + "¿Quién es tu contacto de emergencia?\nEscribe su nombre completo.", null),
        6 => (state, lead + "¿Qué parentesco tiene contigo tu contacto de emergencia?\nPor ejemplo: madre, hermano, pareja.", null),
        7 => (state, lead + "Último dato:\n¿Cuál es el teléfono de tu contacto de emergencia?", null),
        _ => (state, "", null),
    };
    /// <summary>MEN-8: one question per message, about the child, then about the writer.</summary>
    static (Intake State, string Prompt, Choices? Choices) AskForChild(Intake state, string lead) => state.Step switch
    {
        1 => (state, lead + "¿Cuál es el nombre del niño o la niña?\nSolo nombres; los apellidos te los pido enseguida.", null),
        2 => (state, lead + $"¿Y los apellidos de {state.Child}?", null),
        3 => (state, lead + $"¿Cuál es la fecha de nacimiento de {state.Child}?\nPor ejemplo: 03/05/2015", null),
        4 => (state, lead + $"¿Qué sexo aparece en el documento de {state.Child}?\nLo pedimos para su expediente.", new Choices([new("f", "Femenino"), new("m", "Masculino")])),
        GuardianNameStep => (state, lead + "¿Cuál es tu nombre completo?", null),
        GuardianRelationshipStep => (state, lead + $"¿Qué eres de {state.Child}?\nPor ejemplo: madre, padre, tutor legal.", null),
        EmergencySelfStep => (state, lead + "¿El contacto de emergencia eres tú?", new Choices([new("yo", "Sí, yo"), new("otra", "Otra persona")])),
        5 => (state, lead + $"¿Quién es el contacto de emergencia de {state.Child}?\nEscribe su nombre completo.", null),
        6 => (state, lead + $"¿Qué parentesco tiene con {state.Child}?\nPor ejemplo: abuela, tío.", null),
        7 => (state, lead + "Último dato:\n¿Cuál es el teléfono de ese contacto de emergencia?", null),
        _ => (state, "", null),
    };

    /// <summary>A birth date the way people write it here, anywhere in the sentence: day first («12/03/1990», «nací el 12 de marzo de 1990»,
    /// «12 marzo 1990»), month first in words («marzo 12, 1990»), or ISO. Always four digits of year.</summary>
    static DateOnly? Date(string text)
    {
        int day, month, year;
        if (Iso().Match(text) is { Success: true } iso) (year, month, day) = (int.Parse(iso.Groups[1].Value), int.Parse(iso.Groups[2].Value), int.Parse(iso.Groups[3].Value));
        else if (Numeric().Match(text) is { Success: true } n) (day, month, year) = (int.Parse(n.Groups[1].Value), int.Parse(n.Groups[2].Value), int.Parse(n.Groups[3].Value));
        else if (Worded().Match(text) is { Success: true } w && Month(w.Groups[2].Value) is { } worded) (day, month, year) = (int.Parse(w.Groups[1].Value), worded, int.Parse(w.Groups[3].Value));
        else if (MonthFirst().Match(text) is { Success: true } mf && Month(mf.Groups[1].Value) is { } first) (day, month, year) = (int.Parse(mf.Groups[2].Value), first, int.Parse(mf.Groups[3].Value));
        else return null;
        return Valid(year, month, day);
    }

    static int? Month(string word) => Array.IndexOf(Months, word.ToLowerInvariant().Replace("setiembre", "septiembre")) is >= 0 and var index ? index + 1 : null;

    [GeneratedRegex(@"^(?=.*\p{L}{2})[\p{L}\p{M} .'-]{2,100}$")] private static partial Regex Name();
    [GeneratedRegex(@"(?i)^\s*(?:me\s+llamo|mi\s+nombre(?:\s+completo)?\s+es|soy)\s+")] private static partial Regex LeadIn();
    [GeneratedRegex(@"(?i)(?<![\p{L}\d])(\p{L}{4,10})\s+(\d{1,2})(?:\s*,\s*|\s+(?:de|del)\s+|\s+)(\d{4})(?!\d)")] private static partial Regex MonthFirst();
    [GeneratedRegex(@"(?<!\d)(\d{4})-(\d{1,2})-(\d{1,2})(?!\d)")] private static partial Regex Iso();
    [GeneratedRegex(@"(?<!\d)(\d{1,2})[/\-. ](\d{1,2})[/\-. ](\d{4})(?!\d)")] private static partial Regex Numeric();
    /// <summary>Digits a phone is written with. It never runs across «. » or «, »: «…1990. 7000 0001» is a year and a phone.</summary>
    [GeneratedRegex(@"\+?\(?\d[\d)]*(?:[ .\-]\(?\d[\d)]*)*")] private static partial Regex PhoneRun();
    [GeneratedRegex(@"(?i)(?<!\d)(\d{1,2})\s+(?:de\s+)?(\p{L}{4,10})\s+(?:(?:de|del)\s+)?(\d{4})(?!\d)")] private static partial Regex Worded();
}
