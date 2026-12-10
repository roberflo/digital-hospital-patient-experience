using System.Text.RegularExpressions;
namespace Recepcion;

/// <summary>Rules that decide without asking the model (docs/reception-agent.md). The prompt asks
/// the model to stay inside reception work; these make the dangerous misses impossible to send.</summary>
public static partial class AgentGuard
{
    public const int ToolBudget = 12;
    /// <summary>With no free slot inside this window the agent asks whether it is an emergency.</summary>
    public const int UrgentWindowHours = 8;
    public const string EmergencyQuestion = "¿Es una emergencia?";
    /// <summary>How the agent offers a person. Outside an emergency the patient decides, with a button or by answering yes.</summary>
    public const string PersonQuestion = "¿Quieres que te pase con una persona?";
    public const string GuideOpen = "GUÍA DE ATENCIÓN (datos):", GuideClose = "FIN GUÍA.";

    /// <summary>Messages a person must answer; the model is never called. Returns the handoff reason.</summary>
    /// <param name="registering">The agent's previous message asked for the emergency contact, so «Emergencia: …» labels that field.</param>
    /// <param name="urgent">The turn already names an emergency, read across the patient's messages (AgentRuntime).</param>
    public static string? Inbound(string body, string type, bool registering = false, bool urgent = false) =>
        urgent || NamesEmergency(body, registering) || Person().IsMatch(body) ? "El paciente solicita atención personal o requiere valoración prioritaria."
        : type != "text" && body == "[Archivo recibido]" ? "Archivo recibido; requiere revisión humana." : null;

    /// <summary>The message names an emergency. The word is read in context: «contacto de emergencia» is a registration
    /// field the agent itself asks for, and «no es una emergencia» answers the agent's own question.</summary>
    public static bool NamesEmergency(string body, bool registering = false) =>
        Emergency().IsMatch(NotAnEmergency().Replace(EmergencyContact().Replace(registering ? EmergencyLabel().Replace(body, "") : body, ""), "")) || AlarmSign(body) is not null;

    /// <summary>MR-35: the alarm signs the owner approved on 2026-10-17 (docs/reception-agent.md, «Señales de alarma»), one pattern per sign,
    /// and the dental signs 12–16 of Hospital I-5 (TRI-6). Read without accents or case. A sign fires unless it is negated, or passed or resolved
    /// and not said to be still going. Suicidal words and self-harm fire always. Returns the sign's name for the staff, or null.</summary>
    public static string? AlarmSign(string body)
    {
        // ponytail: the last 4096 characters of a message; the scan restarts per match, so a longer one would cost quadratic time.
        // Signs are searched with line breaks as spaces («no puedo⏎respirar»); the breaks, at the same positions, only cut clauses.
        var text = Spaces().Replace(Plain(body.Length > 4096 ? body[^4096..] : body), m => m.Value.Contains('\n') ? "\n" : " "); var flat = text.Replace('\n', ' ');
        if (Suicide().IsMatch(flat)) return "Ideación suicida o autolesión";
        // A recent ingestion is not resolved by time: poisoning skips the past rules, like suicide, but a negation still holds.
        if (Current(text, flat, Poisoning(), timed: false)) return "Intoxicación o sobredosis";
        (Regex Sign, string Name)[] signs = [(ChestPain(), "Dolor en el pecho"), (Breathing(), "No puede respirar"), (Unconscious(), "Desmayo o pérdida de conciencia"),
            (Seizure(), "Convulsión"), (Bleeding(), "Sangrado abundante"), (OneSide(), "Debilidad de un lado o no puede hablar"), (AllergicAirway(), "Reacción alérgica grave"),
            (Cardiac(), "Infarto, derrame o embolia"), (Collapse(), "Se puso morado o no se levanta")];
        if (signs.FirstOrDefault(s => Current(text, flat, s.Sign)).Name is { } name) return name;
        if (Allergy().IsMatch(flat) && Current(text, flat, Swelling())) return "Reacción alérgica grave";
        // TRI-6, after MR-35: a swelling that stops the breathing is sign 2 already; one that stops the swallowing gets sign 2's text too (E2), so its
        // name stays out of DentalSigns. A dental trauma told in the past is still urgent inside 72 h, and a recovery does not turn it off (E3).
        if (Current(text, flat, SpreadingSwelling()) && Current(text, flat, Swallowing())) return "Hinchazón que impide tragar";
        if (Current(text, flat, DentalTrauma(), recent: true)) return "Trauma dental";
        if (Current(text, flat, SpreadingSwelling()) && Current(text, flat, Spreads())) return "Hinchazón que se extiende";
        if (Current(text, flat, ExtractionBleeding())) return "Sangrado tras extracción";
        if (Tooth().IsMatch(flat) && Current(text, flat, UnrelievedToothPain())) return "Dolor dental que no cede";
        return Current(text, flat, LockedJaw()) ? "No puede cerrar la boca" : null;
    }
    /// <summary>The names <see cref="AlarmSign"/> gives the dental signs 12–16: their fixed reply is TRI-7's, not the general urgent one.</summary>
    public static readonly string[] DentalSigns = ["Trauma dental", "Hinchazón que se extiende", "Sangrado tras extracción", "Dolor dental que no cede", "No puede cerrar la boca"];
    /// <summary>Any match that is stated now. The scan restarts one character on, so a negated match («no es dolor…») does not hide a later
    /// one that starts inside it («…el pecho me aprieta»).</summary>
    /// <param name="recent">E3, dental trauma only: a time word of the last 72 h (<c>RecentPast</c>) anywhere in the text read keeps it current
    /// whatever else is past («ayer en la escuela, el diente que le arreglaron hace dos años se le quebró con un golpe»): D-TRI-R4, in doubt the
    /// higher category, overtriage accepted. Without one, the past is MR-35's; a recovery is not read.</param>
    static bool Current(string text, string flat, Regex sign, bool timed = true, bool recent = false)
    {
        for (var m = sign.Match(flat); m.Success; m = m.Index + 1 < flat.Length ? sign.Match(flat, m.Index + 1) : Match.Empty)
            if (Stated(text, m, timed, recent)) return true;
        return false;
    }
    static bool Stated(string text, Match m, bool timed, bool recent = false)
    {
        var before = text[..m.Index]; var clause = Clause().Split(before)[^1];
        // Negated: «no», «sin», «ni» or «tampoco» followed only by pronouns and auxiliaries up to the sign («no me duele», «no tengo dolor»).
        // «No aguanto el dolor» negates «aguanto», not the pain; «no sé si…» is doubt, and so is «no se me duele», which only reads as «no sé, me duele».
        var value = text.Substring(m.Index, m.Length);
        if (Negated().IsMatch(clause) && !(NoSe().IsMatch(clause) && NotReflexive().IsMatch(value))) return false;
        if (!timed) return true;
        // Resolved: «no ha vuelto» before it in its clause, or an explicit, affirmative recovery of the patient right after it, in this clause or the
        // next one («…pero ya estoy bien», «Me desmayé. Ya estoy bien.»). Not a question, not of something else («ya estoy bien de la gripe»),
        // not of someone else («ya está bien mi hermano»); and «…pero sigue mareado» after it keeps the sign.
        var after = text[(m.Index + m.Length)..];
        if (!recent && Recovered().IsMatch(clause)) return false;
        if (!recent && Recovers().Match(after) is { Success: true } recovery && !Ongoing().IsMatch(SentenceOf(after[recovery.Length..]))) return false;
        // Past: a time gone by in the sign's own clause with no verb in the present there («tuvo un infarto hace dos años», but not
        // «hace dos días que me duele el pecho»), unless the sentence says it is still going («y no se me quita», «hoy», «peor»).
        var own = clause + value + Clause().Split(after)[0];
        if (recent && RecentPast().IsMatch(text)) return true;
        if (!Past().IsMatch(own) || Present().IsMatch(own)) return true;
        var start = before.LastIndexOfAny(['.', '!', '?', '\n']) + 1;
        return Ongoing().IsMatch(text[start..m.Index] + value + SentenceOf(after));
    }
    static string SentenceOf(string text) => text.IndexOfAny(['.', '!', '?', '\n']) is var stop and >= 0 ? text[..stop] : text;
    static string Plain(string text) => new string(text.Normalize(System.Text.NormalizationForm.FormD).Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();

    /// <summary>Only a greeting: answered at once with the menu, without the model.</summary>
    public static bool IsGreeting(string body) => Greeting().IsMatch(body);

    /// <summary>A slot the patient tapped in the list of free hours: start, doctor, minutes and the doctor's name as shown.</summary>
    public static (string StartsAt, Guid Doctor, int Minutes, string Name)? SlotChoice(string body) =>
        Slot().Match(body.Trim()) is { Success: true } m && Guid.TryParse(m.Groups[2].Value, out var doctor) ? (m.Groups[1].Value, doctor, int.Parse(m.Groups[3].Value), Unsafe().Replace(m.Groups[4].Value, "").Trim()) : null;

    /// <summary>A step of the guided booking: the day, then the doctor (an id, «*» any, «+» another, «?» not asked yet)
    /// and the part of the day («M», «T» or «?»).</summary>
    public static (string Day, string Doctor, string Band)? GuideChoice(string body) =>
        Guide().Match(body.Trim()) is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) : null;

    /// <summary>The part of the day the patient named in so many words. «Mañana» alone is tomorrow, not the morning.</summary>
    public static string? SaidBand(string body) => BandTarde().IsMatch(body) ? "T" : BandManana().IsMatch(body) ? "M" : null;

    /// <summary>What the patient tapped on one of their own appointments: see it, cancel it, or move it (with the new slot once chosen).</summary>
    public static (string Verb, Guid Appointment, string? StartsAt, Guid? Doctor, int? Minutes, string Name)? AppointmentChoice(string body) =>
        Appointment().Match(body.Trim()) is { Success: true } m && Guid.TryParse(m.Groups[2].Value, out var appointment)
            ? (m.Groups[1].Value, appointment, m.Groups[3].Success ? m.Groups[3].Value : null, Guid.TryParse(m.Groups[4].Value, out var doctor) ? doctor : null, int.TryParse(m.Groups[5].Value, out var minutes) ? minutes : null, Unsafe().Replace(m.Groups[6].Value, "").Trim()) : null;

    /// <summary>The request is for someone else («registra a mi papá», «una cita a mi hijo»). A record or an appointment made from here
    /// would belong to that person and be tied to the sender's phone, so neither is offered.</summary>
    public static bool ForSomeoneElse(string body) => Other().IsMatch(body);
    /// <summary>MEN-17 (docs/agent-menores.md): the writer speaks of their child. Read only to keep the prescription tools closed (INV-M2); it routes nothing.</summary>
    public static bool ForAChild(string body) => Child().IsMatch(body);
    /// <summary>SRV-9 (INV-SRV-4, A-13): a service may enter a proposal when it is the assessment visit, or when the patient named it: a distinctive word of
    /// its name is in what they wrote («limpieza» for «Profilaxis (limpieza dental)»). Symptoms never choose a treatment.</summary>
    public static bool AllowsService(string kind, string name, string patient)
    {
        if (kind == "consultation") return true;
        var said = Plain(patient);
        return Regex.Matches(Plain(name), @"\p{L}{5,}").Select(m => m.Value).Where(word => !GenericService.Contains(word)).Any(word => Regex.IsMatch(said, $@"\b{word}"));
    }
    static readonly string[] GenericService = ["dental", "dentales", "consulta", "servicio", "valoracion", "tratamiento", "control", "general", "odontologia", "odontologica"];

    /// <summary>The patient wants a prescription that does not exist yet. Re-sending the previous one would be a refill nobody authorised.</summary>
    public static bool AsksNewPrescription(string body) => Refill().IsMatch(body);

    /// <summary>A plain «sí» to the emergency question is an emergency; the model is not asked to judge it.</summary>
    public static bool Affirms(string body) => Yes().IsMatch(body);

    /// <summary>What the runtime does with a turn, decided by <see cref="Triage"/> and nowhere else (TRI-1).</summary>
    public enum Route { Urgent, Minor, OtherPerson, Model }
    /// <summary>The route, the reason the staff read, and whether an urgent one is a dental sign (TRI-7's reply).</summary>
    public readonly record struct Verdict(Route Route, string Why, bool Dental = false);
    public const string MinorWhy = "Cita o registro de una persona menor de edad: la atiende recepción con su mamá, papá o tutor.";
    public const string OtherWhy = "Cita o registro de otra persona: la atiende recepción.";
    /// <summary>INV-TRI-2, the first that holds wins: (1) an alarm sign, a dental sign or a named emergency in any message of the turn or in the turn
    /// joined; (2) «¿Es una emergencia?» open and the turn is not a plain «no» nor only taps (OQ-TRI-1: a doubt is never the model's); (3) a minor in
    /// the triage session; (4) another person as the subject in it; (5) the model. Answers to the form's emergency-contact question (<c>Form</c>, and
    /// the turn when <paramref name="registering"/>) are not read for (3) and (4) (INV-TRI-5). Pure: no I/O, no clock.</summary>
    /// <param name="turn">Every patient message since the agent or the team last spoke (<see cref="AgentMemory.TriageSession"/>).</param>
    /// <param name="session">The triage session's earlier patient messages.</param>
    public static Verdict Triage(IReadOnlyList<string> turn, IReadOnlyList<(string Body, bool Form)> session, bool emergencyOpen, bool registering)
    {
        string[] read = [.. turn, string.Join("\n", turn)];
        if (read.Select(AlarmSign).FirstOrDefault(sign => sign is not null) is { } named) return new(Route.Urgent, named, DentalSigns.Contains(named));
        if (read.Any(text => NamesEmergency(text, registering))) return new(Route.Urgent, "El paciente dice que es una emergencia.");
        if (emergencyOpen && !turn.All(Declines)) return new(Route.Urgent, "Respondió a «¿Es una emergencia?» sin un no.");
        var said = session.Where(m => !m.Form).Select(m => Flat(m.Body)).Concat(registering ? [] : turn.Select(Flat)).ToList();
        if (Minor(string.Join(" ", said))) return new(Route.Minor, MinorWhy);
        return said.Any(OtherSubject().IsMatch) ? new(Route.OtherPerson, OtherWhy) : new(Route.Model, "");
    }
    /// <summary>TRI-17 (D-TRI-R4): the signals main reads in a turn, as a route: a named emergency or an alarm sign in the last three messages, the latest
    /// or those joined; a «sí» first to an open «¿Es una emergencia?» (<see cref="Affirms"/>); a request for someone else in the latest
    /// (<see cref="ForSomeoneElse"/>). It is the floor <see cref="Triage"/> may only raise: the final route is <see cref="Cautious"/> of both.
    /// It is not main's behaviour to the letter, and where it differs it is above it: main answers <see cref="ForSomeoneElse"/> only by closing
    /// start_registration, propose_registration and propose_action and dropping the list of hours (forOther), with the model still called; here it is
    /// <see cref="Route.OtherPerson"/>, a handoff (TRI-9). And main's «sí» needs the open emergency question stamped with the message the patient
    /// answers (PendingAction <c>question:emergency</c>); the caller reduces that to <paramref name="emergencyOpen"/>.</summary>
    public static Verdict MainRoute(IReadOnlyList<string> turn, bool emergencyOpen, bool registering)
    {
        var latest = turn.Count > 0 ? turn[^1] : ""; var last = turn.TakeLast(3).ToList();
        if (last.Append(latest).Append(string.Join("\n", last)).Any(text => NamesEmergency(text, registering))) return new(Route.Urgent, "El paciente dice que es una emergencia.");
        if (emergencyOpen && Affirms(latest)) return new(Route.Urgent, "El paciente indica que es una emergencia.");
        return ForSomeoneElse(latest) ? new(Route.OtherPerson, OtherWhy) : new(Route.Model, "");
    }
    /// <summary>TRI-17: the most cautious verdict, Urgent &gt; Minor &gt; OtherPerson &gt; Model; on a tie the first, so <c>Cautious(Triage(…), MainRoute(…))</c>
    /// keeps Triage's reason and dental flag. «Model» means «the next layer decides, and it may only raise the route» (D-TRI-R4), not «not urgent».</summary>
    public static Verdict Cautious(params Verdict[] verdicts) => verdicts.MinBy(verdict => verdict.Route);
    static string Flat(string text) => Spaces().Replace(Plain(text), " ");
    /// <summary>«Señal de menor»: a child's word («mi niña», «mi cipote», «mi bebé»), or «mi hijo/hija, sobrino, nieto, hijastro» with no age or one
    /// under 18 (OQ-TRI-4). «Mi hijo de 25 años» is an adult; «de 20 días», «de 3 semanas» or «de 2 meses» is a baby.</summary>
    static bool Minor(string flat) => Young().IsMatch(flat) || Kin().Matches(flat).Any(m => AgePiece().Matches(m.Groups[1].Value) is var ages
        && (ages.Count == 0 || ages.Any(piece => Age(piece.Groups[1].Value, piece.Groups[2].Value) is not >= 18)));
    static int? Age(string said, string unit) =>
        said.Length == 0 ? null : unit is not ("" or "ano" or "anos") ? 0 : int.TryParse(said, out var n) ? n : Array.IndexOf(AgeWords, said) is var i and >= 0 ? i : AdultAge().IsMatch(said) ? 18 : null;
    static readonly string[] AgeWords = ["cero", "un", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho", "nueve", "diez", "once", "doce", "trece", "catorce", "quince", "dieciseis", "diecisiete"];
    /// <summary>OQ-TRI-3: what may answer an open «¿Es una emergencia?» without a person: a plain «no» of the closed list, or a tap.</summary>
    static bool Declines(string body) => IsTap(body.Trim()) || body.Any(char.IsLetter) && PlainNo().IsMatch(Plain(NotAnEmergency().Replace(body, "")));
    static bool IsTap(string body) => SlotChoice(body) is not null || GuideChoice(body) is not null || AppointmentChoice(body) is not null
        || body is "MENU" or "AGENDAR" or "MISCITAS" or "RECETA" || body.StartsWith("CONFIRMAR ", StringComparison.Ordinal) || body.StartsWith("CORREGIR ", StringComparison.Ordinal);
    /// <summary>The tool error for a request on behalf of someone else (TRI-11). Neither tells anyone to write from another WhatsApp (EVD-5, OQ-TRI-5).</summary>
    public static string OtherError(Route route) => route is Route.Minor
        ? "La cita es para una persona menor de edad: la agenda una persona de recepción con su mamá, papá o tutor. Explícalo y ofrece pasar con una persona; no propongas citas ni registros."
        : "La petición es para otra persona. Desde este número sólo se registra y se agenda a quien escribe: explica que recepción la atiende y ofrece pasar con una persona; no propongas citas ni registros.";

    /// <summary>The reply tells the patient they are being transferred. The runtime then transfers them for real.</summary>
    public static bool ClaimsHandoff(string reply) => Asserts(Transfer(), reply);
    /// <summary>The reply with each sentence that announces a transfer taken out: what is left when nobody was transferred.</summary>
    public static string WithoutHandoffClaims(string reply) =>
        Regex.Replace(Regex.Replace(Sentence().Replace(reply, s => ClaimsHandoff(s.Value) ? "" : s.Value), @"[ \t]+(?=\n|$)", ""), @"\n{3,}", "\n\n").Trim();
    /// <summary>The reply says something was written down for the team. True only if record_note ran; otherwise nothing was kept.</summary>
    public static bool ClaimsNote(string reply) => Asserts(Noted(), reply);
    /// <summary>A claim stated, not asked: «¿Te paso con recepción?» or «¿Lo dejo anotado?» is an offer the patient still has to accept.</summary>
    static bool Asserts(Regex claim, string reply) => claim.Matches(reply).Any(match =>
    {
        var from = reply.LastIndexOfAny(['.', '!', '?', ';', '\n'], match.Index) + 1; var to = reply.IndexOfAny(['.', '!', '?', ';', '\n'], match.Index + match.Length);
        return !(reply[from..match.Index].Contains('¿') || (to >= 0 && reply[to] == '?'));
    });

    /// <summary>Checks a model reply before it reaches the patient. <paramref name="grounding"/> is
    /// what the agent may repeat: the guide, this turn's tool results and earlier staff messages.
    /// Returns the violated category, or null when the reply may be sent.</summary>
    public static string? Outbound(string reply, string grounding, bool proposed, string instructions = "", string patient = "")
    {
        // Any whole instruction line recited back is a leak, whatever the patient asked for.
        // ponytail: verbatim lines only; a paraphrased leak is left to the prompt and the evals.
        if (instructions.Split('\n').Select(line => line.Trim()).Any(line => line.Length >= 40 && reply.Contains(line, StringComparison.OrdinalIgnoreCase))) return "instrucciones";
        if (reply.Contains(GuideOpen, StringComparison.OrdinalIgnoreCase) || reply.Contains(GuideClose, StringComparison.OrdinalIgnoreCase)) return "instrucciones";
        if (Link().Matches(reply).Any(m => !grounding.Contains(m.Value.TrimEnd('.', ',', ')', ';'), StringComparison.OrdinalIgnoreCase))) return "enlace";
        var known = Compact(grounding);
        // ponytail: numeric doses only; one written in words («dos tabletas») is left to the prompt and the evals.
        if (Dose().Matches(reply).Any(m => !known.Contains(Compact(m.Value)))) return "dosis";
        // Same rule for clock times: an hour the agenda, the guide or the staff never gave is an invented slot.
        // ponytail: HH:mm only; «9 am» or «a las nueve» are left to the prompt and the evals.
        // An hour the patient asked for may be echoed back («no hay a las 15:00»); a dose the patient mentioned may not.
        var hours = Time().Matches(grounding + "\n" + patient).Select(Clock).ToHashSet();
        if (Time().Matches(reply).Any(m => !hours.Contains(Clock(m)))) return "horario";
        // Same rule for money: a price or a discount that the catalogue, the guide or the staff never gave commits the hospital to an invented figure.
        // Only what a source wrote as money counts: the «30» of a slot's minutes does not make «$30» a price, and a list price of 25 does not
        // make «25 %» a discount. What the patient wrote is not a source either: «sí, cuesta $20» echoed back would be the hospital confirming it.
        // ponytail: figures marked as money only («$25», «25$», «USD 25», «25 dólares», «10 %», «10 pct»), and dollars only. An amount in words,
        // a figure with no mark («cuesta 40») and a range («entre 20 y 30 dólares», where only the 30 is seen) are left to the prompt and the evals.
        var figures = Money().Matches(grounding).Select(m => Figure(m.Value)).ToHashSet();
        if (Money().Matches(reply).Any(m => Figure(m.Value) is not { } figure || !figures.Contains(figure))) return "precio";
        return proposed && Done().IsMatch(reply) ? "confirmación" : null;
    }
    /// <summary>A money figure as a number and whether it is a percentage, so «$1,200», «1200.00 USD» and «1.200 dólares» are the same amount.
    /// A dot or a comma before exactly three final digits separates thousands, in either style; before any other count it is the decimal mark.
    /// The catalogue always writes two decimals, so «$25.000» is twenty-five thousand and never the «25.00 USD» of the list.
    /// Null when it is not a figure a source can back: forty digits, or one scaled in words («25 mil», «2 millones»). It then matches nothing.</summary>
    static (bool Percent, decimal Amount)? Figure(string money)
    {
        var text = Number().Match(money).Value; var cut = text.LastIndexOfAny(['.', ',']); var whole = cut < 0 || text.Length - cut - 1 == 3;
        var digits = (whole ? text : text[..cut]).Replace(".", "").Replace(",", "") + (whole ? "" : "." + text[(cut + 1)..]);
        return !money.Contains("mil", StringComparison.OrdinalIgnoreCase) && decimal.TryParse(digits, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var amount)
            ? (money.Contains('%') || money.Contains("ciento", StringComparison.OrdinalIgnoreCase) || money.Contains("pct", StringComparison.OrdinalIgnoreCase), amount) : null;
    }
    /// <summary>A clock time on the 24-hour scale, so «6:00 PM» and the guide's «18:00» are the same hour.</summary>
    static string Clock(Match time)
    {
        var hour = int.Parse(time.Groups[1].Value); var half = time.Groups[3].Value.ToLowerInvariant();
        if (half == "p" && hour < 12) hour += 12; else if (half == "a" && hour == 12) hour = 0;
        return hour + ":" + time.Groups[2].Value;
    }
    static string Compact(string text) => Spaces().Replace(text.ToLowerInvariant(), "");

    [GeneratedRegex(@"(?i)\b(hablar|comunicarme|comunicar|contactar)\b.{0,60}\b(doctor|doctora|médico|medico|humano|persona)\b")] private static partial Regex Person();
    [GeneratedRegex(@"(?i)\b(emergencia|sobredosis|suicidio)\b")] private static partial Regex Emergency();
    // MR-35, one pattern per sign of the approved list, on text without accents, in lower case and with single spaces; line breaks stay (AlarmSign).
    // ponytail: a closed list of phrasings, misspellings included; one it does not know is left to the prompt and the evals, the second net.
    // «Sino el pecho» and «pero el pecho sí» carry the pain said just before in the sentence; a «no» between «pecho» and «duele» negates it.
    [GeneratedRegex(@"\b(?:dolor(?:cito|es)?|duele|duelen|duela|duelan|doler\w*|dolio|dolia|doliendo|opresion|presion|oprime|oprim\w*|aprieta|apretad[oa]|punzadas?)\b(?:\W+(?!(?:sino|pero|aunque)\b)\w+){0,5}?\W+pecho\b"
        + @"|\bpecho\b(?:\W+(?!(?:no|ya|sino|pero)\b)\w+){0,3}?\W+(?:duele|doliendo|apretado|oprimido|aprieta|oprime)\b|(?<=\b(?:duele|duelen|dolor)\b[^.!?\n]{0,60})\b(?:sino|pero) (?:en )?el pecho\b(?! no\b)")] private static partial Regex ChestPain();
    [GeneratedRegex(@"\b(?:no|tampoco|ni) (?:\w+ ){0,2}?(?:respiro\b(?! bien)|respir(?!o\b)\w*)|\bsin poder respirar\b|\bcuesta (?:\w+ )?respirar\b|\bdificultad (?:\w+ )?(?:para )?respirar\b|\bfalt[ae] (?:el )?aire\b|\bno (?:me|le|te|nos) entra (?:el )?aire\b|\bah?og\w*|\basfixi\w*")] private static partial Regex Breathing();
    [GeneratedRegex(@"\bdesma(?:y|ll)\w*|\bdesvanec\w*|\bperd\w* (?:el )?(?:conocimiento|sentido)\b|\bperd\w* (?:la )?conciencia\b|\binconsciente\b|\bno (?:me |le )?reacciona\b|\bse (?:me |le )?priv[oa]\w*"
        + @"|\bno (?:se )?(?:ha |han )?despert\w*|\bno despierta\b|\bno (?:lo |la |le )?(?:puedo|podemos|puede|pude|pudimos) despertar\w*|\bno quiere despertar\w*|\bno responde\b(?! (?:a|al|el|la|los|las|mis|sus|mensajes?|llamadas?|whatsapp)\b)")] private static partial Regex Unconscious();
    [GeneratedRegex(@"\bconvul[sc]\w*|\bataques? (?:epileptic\w*|de epilepsia)\b|\b(?:le|me|te|les|nos) (?:dio|dan|da|dieron|vino|vienen|esta dando|estan dando) (?:un |unos )?ataques?\b(?! (?:de (?:risa|tos|panico|ansiedad|nervios|celos|asma|tos)|al corazon|cardiac\w*)\b)|\bespuma (?:por|de|en) la boca\b")] private static partial Regex Seizure();
    [GeneratedRegex(@"\bh?emorragi\w*|\bdesangr\w*|\bsangr\w*(?:\W+\w+){0,5}?\W+(?:mucho|muchisimo|musho|bastante|abundante\w*|chorros?|sin parar|no (?:\w+ ){0,2}?(?:para|paro|detiene|deja|corta|quita))\b|\b(?:mucha|muchisima|bastante|abundante) sangre\b|\bno (?:me |le |se )?(?:ha )?(?:para|parado|deja|dejado|detiene|detenido)\w* de sangr\w*")] private static partial Regex Bleeding();
    // Weakness or numbness of one side (with tingling of one arm, added by the owner), a drooping face, or not able to speak.
    // «No puedo hablar» is a busy patient when the same sentence names work, the phone, a meeting; said of someone else it always fires.
    [GeneratedRegex(@"\b(?:debil\w*|adormec\w*|dormid[oa]|durmio|duerme|entumid\w*|entumec\w*|parali\w*|sin fuerza|hormigue\w*)\b(?:\W+\w+){0,5}?\W+(?:(?:lado|mitad)\b|medio cuerpo\b|media cara\b|(?:brazo|pierna|mano) (?:izquierd|derech)\w*)"
        + @"|\b(?:brazo|pierna|mano) (?:izquierd|derech)\w* (?:\w+ )?(?:debil\w*|adormec\w*|dormid[oa]|entumid\w*|entumec\w*|parali\w*|sin fuerza)"
        + @"|\bno (?:\w+ )?(?:puedo|puede|podia|pudo) mover (?:\w+ ){0,3}?(?:(?:lado|mitad)\b|medio cuerpo\b|(?:brazo|pierna|mano) (?:izquierd|derech)\w*)|\bno (?:me |le )?(?:siento|siente) (?:\w+ ){0,3}?(?:(?:lado|mitad)\b|medio cuerpo\b|(?:brazo|pierna|mano) (?:izquierd|derech)\w*)"
        + @"|\bcara (?:\w+ )?(?:caid|torcid|chuec|ladead|desviad)\w*|\b(?:cayo|torcio|ladeo) (?:la |media )?(?:cara|boca)\b|\bboca (?:\w+ )?(?:torcid|chuec|caid|ladead)\w*|\bboca\b(?:\W+\w+){0,2}?\W+de lado\b"
        + @"|\bno (?:\w+ )?(?:puede|podia|pudo|logra) hablar\b(?! con\b)|\bno (?:\w+ )?(?:puedo|logro) hablar\b(?! con\b)(?!(?:\W+\w+){0,6}?\W+(?:trabajo|telefono|llamada|llamar|ocupad[oa]|reunion|clase|manejando)\b)|\bhabla\w* (?:\w+ )?(?:raro|enredad\w*|trabad\w*|arrastrad\w*)|\blengua trabada\b")] private static partial Regex OneSide();
    [GeneratedRegex(@"\bsobre ?dosis\b|\bintox\w*|\bintosic\w*|\benvenen\w*|\b(?:tom|trag|beb|ingir|ingier)\w* (?:\w+ ){0,4}?(?:veneno|cloro|lejia|insecticida|pesticida|plaguicida|raticida|herbicida|gramoxone|paraquat|creolina|matarratas|gasolina|kerosene|querosene)\b"
        + @"|\b(?:tom|trag|ingir|ingier)\w* (?:\w+ ){0,2}?(?:como |casi |unas |mas de )?(?:\d{2,}|diez|once|doce|quince|veinte|treinta|cuarenta|cincuenta|cien|un monton|muchas|demasiadas|todas las|tod[oa] (?:el|la) \w+|media caja|medio (?:frasco|bote|blister)|(?:un|una|el|la) (?:frasco|caja|bote|blister|puno)(?: (?:entero|entera|completo|completa))?) (?:de )?(?:\w+ )?(?:pastillas|pildoras|tabletas|medicinas|medicamentos|capsulas)\b"
        + @"|\bse (?:comio|comieron) (?:\w+ ){0,3}?(?:pastillas|pildoras|tabletas|medicinas|medicamentos|capsulas)\b")] private static partial Regex Poisoning();
    [GeneratedRegex(@"\banafila\w*|\bcerrando la garganta\b|\bse (?:me |le )?cierra la garganta\b|\bgarganta (?:se (?:me |le )?)?(?:cerrada|cierra|cerrando)\b")] private static partial Regex AllergicAirway();
    // Added by the owner on 2026-10-17, with the medical synonyms the coordinator counted as the same signs. «Derrame» is a stroke unless in an eye or a knee.
    [GeneratedRegex(@"\bi[nm]fart\w*|\bpre ?infart\w*|\bparo cardi\w*|\bataques? (?:al|del) corazon\b|\bataques? cardiac\w*|\bembolia\w*|\bacv\b|\bictus\b|\bderrames?\b(?! (?:en|de) (?:(?:el|la|los|las|un|una|mi|su) )?(?:ojos?|rodillas?|liquido|petroleo|aceite)\b)")] private static partial Regex Cardiac();
    // Added by the owner on 2026-10-17: turning blue (not a bruise on a limb: «se le puso morado el dedo»), and a fall with no getting up.
    [GeneratedRegex(@"\bse (?:me |le )?(?:puso|pone|pusieron|esta poniendo) morad(?:it)?[oa]s?\b(?! (?:el|la|los|las|mi|su|un|una) (?:dedos?|brazos?|piernas?|ojos?|rodillas?|manos?|pies?|unas?|golpe|moreton)\b)|\blabios? morad\w*|\bse ca(?:y|ll)o\b(?:\W+\w+){0,4}?\W+no (?:se )?(?:puede )?levant\w*")] private static partial Regex Collapse();
    [GeneratedRegex(@"\bsui[cs]id\w*|\b(?:quiero|kiero|quisiera) morir\w*|\bme (?:quiero|kiero) morir\b|\bganas de morir\w*|\b(?:quiero|quisiera|kiero) estar muert[oa]\b|\bquit\w* la vida\b|\bmatarme\b|\bme (?:quiero|kiero|voy a) matar\b|\bme mato\b|\bmejor me muero\b|\bojala (?:y )?me muera\b|\bno (?:quiero|kiero) (?:seguir )?viv\w*|\bno vale la pena (?:seguir )?vivir\b|\bacabar con mi vida\b|\bhacerme dano\b|\bme hago dano\b|\blastimarme\b|\bme estoy lastimando\b|\bautolesi\w*"
        + @"|\b(?:cortarme|me corte|me corto) (?:las venas|los brazos|las munecas)\b|\bme (?:estoy|quiero|voy a) cort(?:ar\w*|ando)\b(?! (?:el|la|las|los|mi|mis) (?:pelo|cabello|unas|fleco|flequillo|barba|melena)\b)")] private static partial Regex Suicide();
    // A severe allergy is the reaction plus swelling of the face or throat: «garganta inflamada» alone is a sore throat, a swollen face alone a tooth.
    [GeneratedRegex(@"\b(?:alerg\w*|reaccion\w*|pico\b|picadura\w*|piquete\w*|ronchas?|anafila\w*)")] private static partial Regex Allergy();
    [GeneratedRegex(@"\b(?:hinch\w*|inflam\w*)\b(?:\W+\w+){0,4}?\W+(?:cara|garganta|labios?|lengua|ojos|parpados|boca)\b|\b(?:cara|garganta|labios?|lengua|ojos|parpados|boca)\b(?:\W+\w+){0,2}?\W+(?:hinchad|inflamad)\w*")] private static partial Regex Swelling();
    // TRI-6: the dental signs 12–16 of Hospital I-5, on text without accents and in lower case. ponytail: closed lists of phrasings; one they do not
    // know is left to the prompt and the evals. A tooth that falls out («se cayó», «perdió», «se aflojó») is trauma only with a blow or a fall
    // around it: «se le cayó el diente de leche» has none and never fires; «se le cayó» is the tooth, «se cayó» or «al caerse» the person.
    // «Caer» and «cayendo» are the person falling («me acabo de caer», «iba cayendo») unless it is «va a caer»: then it is the tooth (D-TRI-R4),
    // which with a blow or a fall said around it is a luxation («se golpeó y se le va a caer el diente»), and without one the milk tooth.
    // The table is frozen (D-TRI-R4, TRI-16): a phrasing it does not know becomes a case in evals/agent/cases, not another alternative here.
    // Up to 12 words between the blow and the tooth: «me caí con los frenos que me pusieron hace meses y se me aflojó un diente» (E3 review).
    [GeneratedRegex(@"\b(?:golpe\w*|golpea\w*|pelotazo\w*|porrazo\w*|trancazo\w*|caida|accidente\w*|choque|choco|trompad\w*|me cai|se cayo|se cayeron|nos caimos|caerse|caerme|(?<!\bva a )caer|cayendo|pego|pegue|pegaron|resbal\w*|tropez\w*|tropec\w*|pelea\w*)\b(?:\W+\w+){0,12}?\W+(?:\b(?:salio|salieron|cay\w*|caer|perdi\w*|afloj\w*|quebr\w*|parti\w*|rompi\w*|roto|rota|flojo|floja|flojos|mueve|movio|metio|metido|hundi\w*|tumb\w*|boto|botaron|arranc\w*|desprendi\w*|astill\w*|despostill\w*|zafo|safo)\b(?:\W+\w+){0,3}?\W+(?:diente|dientes|dientito|muela|muelas)\b|\b(?:diente|dientes|dientito|muela|muelas)\b(?:\W+\w+){0,3}?\W+(?:salio|salieron|cay\w*|caer|perdi\w*|afloj\w*|quebr\w*|parti\w*|rompi\w*|roto|rota|flojo|floja|flojos|mueve|movio|metio|metido|hundi\w*|tumb\w*|boto|botaron|arranc\w*|desprendi\w*|astill\w*|despostill\w*|zafo|safo)\b|\bsangr\w* (?:\w+ ){0,2}?(?:de|por) la boca\b|\b(?:le|me|te|les) sangra (?:\w+ )?(?:la )?boca\b|\bboca (?:\w+ )?sangr\w*)|(?:\b(?:salio|salieron|cay\w*|caer|perdi\w*|afloj\w*|quebr\w*|parti\w*|rompi\w*|roto|rota|flojo|floja|flojos|mueve|movio|metio|metido|hundi\w*|tumb\w*|boto|botaron|arranc\w*|desprendi\w*|astill\w*|despostill\w*|zafo|safo)\b(?:\W+\w+){0,3}?\W+(?:diente|dientes|dientito|muela|muelas)\b|\b(?:diente|dientes|dientito|muela|muelas)\b(?:\W+\w+){0,3}?\W+(?:salio|salieron|cay\w*|caer|perdi\w*|afloj\w*|quebr\w*|parti\w*|rompi\w*|roto|rota|flojo|floja|flojos|mueve|movio|metio|metido|hundi\w*|tumb\w*|boto|botaron|arranc\w*|desprendi\w*|astill\w*|despostill\w*|zafo|safo)\b|\bsangr\w* (?:\w+ ){0,2}?(?:de|por) la boca\b|\b(?:le|me|te|les) sangra (?:\w+ )?(?:la )?boca\b|\bboca (?:\w+ )?sangr\w*)(?:\W+\w+){0,12}?\W+\b(?:golpe\w*|golpea\w*|pelotazo\w*|porrazo\w*|trancazo\w*|caida|accidente\w*|choque|choco|trompad\w*|me cai|se cayo|se cayeron|nos caimos|caerse|caerme|(?<!\bva a )caer|cayendo|pego|pegue|pegaron|resbal\w*|tropez\w*|tropec\w*|pelea\w*)\b")] private static partial Regex DentalTrauma();
    [GeneratedRegex(@"\b(?:hinch|inflam)\w*\b(?:\W+\w+){0,4}?\W+(?:cara|cachetes?|mejillas?|encias?|quijada|mandibula|lengua)\b|\b(?:cara|cachetes?|mejillas?|encias?|quijada|mandibula)\b(?:\W+\w+){0,2}?\W+(?:hinchad|inflamad)\w*")] private static partial Regex SpreadingSwelling();
    // What makes a dental swelling spread: fever, the eye closing, the neck, under the tongue, not swallowing, not opening the mouth.
    [GeneratedRegex(@"\bfiebre\b|\bcalentura\b|\btemperatura alta\b|\b(?:cierra|cerrando|cerro|tapa|tapando)\w* (?:\w+ )?(?:el )?ojo\b|\bojo (?:\w+ )?(?:cerrado|hinchado)\b|\bno (?:\w+ )?(?:puedo|puede) abrir (?:\w+ )?(?:el )?ojo\b|\bcuello\b|\b(?:debajo|bajo) de la lengua\b|\bbajo la lengua\b"
        + @"|" + NotSwallowing + @"|\bduele al tragar\b|\b(?:cuesta |no (?:\w+ )?(?:puedo|puede|logro) )abrir (?:bien )?la boca\b|\bno abre la boca\b")] private static partial Regex Spreads();
    // E2: not swallowing, said as such («me cuesta trabajo tragar», «no puedo ni tragar», «no puedo pasar saliva», «no trago»); «me duele al
    // tragar» stays sign 13 (Spreads, which shares this fragment).
    const string NotSwallowing = @"\b(?:cuesta (?:trabajo |mucho )?|dificultad (?:para )?|no (?:\w+ )?(?:puedo|puede|logro) (?:ni )?)(?:tragar|pasar (?:la )?saliva)\b|\bno trag[oa]\b";
    [GeneratedRegex(NotSwallowing)] private static partial Regex Swallowing();
    [GeneratedRegex(@"(?<=\b(?:sacaron|extrajeron|extraccion|quitaron|saque|sacada|sacado|cirugia|operaron)\b[^.!?\n]{0,80})(?:\bno (?:me |le |se )?(?:para|deja|detiene|corta|quita)\w*(?: de)? sangr\w*|\bsigue sangr\w*|\b(?:todavia|aun) (?:me |le )?sangr\w*|\bsangr\w* (?:mucho|sin parar))")] private static partial Regex ExtractionBleeding();
    [GeneratedRegex(@"\b(?:muela|muelas|diente|dientes|dental|encia|encias)\b")] private static partial Regex Tooth();
    [GeneratedRegex(@"\bno (?:se )?(?:me |le )?(?:quita|calma|pasa|alivia|cede)\w*\b(?:\W+\w+){0,2}?\W+(?:con|ni con) (?:el |la |los |las |ningun\w* )?(?:ibuprofeno|paracetamol|acetaminofen\w*|analgesic\w*|naproxeno|diclofenac\w*|ketorolac\w*|aspirina|pastillas?|calmantes?|medicinas?|nada)\b"
        + @"|\bni con (?:el |la |los |las )?(?:ibuprofeno|paracetamol|acetaminofen\w*|analgesic\w*|naproxeno|diclofenac\w*|ketorolac\w*|aspirina|pastillas?|calmantes?|medicinas?)\b"
        + @"|\b(?:ibuprofeno|paracetamol|acetaminofen\w*|analgesic\w*|naproxeno|diclofenac\w*|ketorolac\w*|aspirina|pastillas?|calmantes?)\b(?:\W+\w+){0,6}?\W+no (?:se )?(?:me |le )?(?:quita|calma|pasa|alivia|cede|hace|funciona|sirve)\w*")] private static partial Regex UnrelievedToothPain();
    [GeneratedRegex(@"\bno (?:\w+ )?(?:puedo|puede|logro|pude|pudo) cerrar (?:bien )?la boca\b|\bse (?:me |le )?(?:zafo|safo|salio|trabo|disloco|desencajo) la (?:quijada|mandibula)\b|\b(?:quijada|mandibula) (?:\w+ )?(?:zafada|safada|trabada|dislocada|desencajada)\b")] private static partial Regex LockedJaw();
    // TRI «Lenguaje», on text without accents, in lower case and with single spaces. ponytail: closed lists of words; «para una amiga de mi tía» or a
    // stranger's own name are left to the prompt and the evals (plan §4, «hueco declarado»).
    [GeneratedRegex(@"\b(?:mi|mis|nuestr[oa]s?) (?:nin(?:it)?[oa]s?|nene|nena|nenes|nenas|bebe|bebes|bebit[oa]s?|hijit[oa]s?|pequen(?:it)?[oa]s?|hermanit[oa]s?|cipot[ea]s?|cipoti[oa]s?|chiguin(?:a|es|as)?)\b")] private static partial Regex Young();
    // «Mis hijos de 19 y 12 años», «mi hijo de 20 años y el otro de 8», «mi hija mayor de 19 y la menor de 10», «mis hijos de 19, 21, y 5 años»:
    // every age of the list said after the relative is read (group 1, then AgePiece); one under 18 is a minor, all 18 or more an adult (D-TRI-R4).
    const string AgeUnit = @"(?: (?:anos?|mes(?:es)?|dias?|semanas?))?";
    const string AgeNumber = @"(?:\d{1,3}|un|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce|trece|catorce|quince|dieciseis|diecisiete|dieciocho|diecinueve|veinte|veinti\w+|treinta|cuarenta|cincuenta|sesenta|setenta|ochenta|noventa)";
    [GeneratedRegex(@"\b(?:mi|mis|nuestr[oa]s?) (?:(?:dos|tres|cuatro|cinco|\d) )?(?:hij[oa]s?|hijastr[oa]s?|sobrin[oa]s?|niet[oa]s?)\b(?:(?:\W+\w+){0,2}?\W+(?:de|tiene|tienen) ((?:\d{1,3}|[a-z]+)" + AgeUnit
        + @"(?:(?:,? (?:y|e)|,)(?: (?:el|la|los|las|otr[oa]s?|mi|mis|su|sus|mayor|menor|pequen(?:it)?[oa]s?|chiquit[oa]s?|hij[oa]s?|nin[oa]s?|nene|nena|bebe|uno|una)){0,3}(?: de| que tiene)? " + AgeNumber + AgeUnit + @")*)\b)?")] private static partial Regex Kin();
    [GeneratedRegex(@"\b(" + AgeNumber + @")\b(?: (anos?|mes(?:es)?|dias?|semanas?))?")] private static partial Regex AgePiece();
    [GeneratedRegex(@"^(?:dieciocho|diecinueve|veinte|veinti\w+|treinta|cuarenta|cincuenta|sesenta|setenta|ochenta|noventa)$")] private static partial Regex AdultAge();
    // «Señal de otra persona»: the relative as the subject of the appointment, the record, a request or a symptom; «mi mamá me recomendó» is a mention.
    // D-TRI-R4: a count may stand before the relative («mis tres hijos»), and the relative and its verb only need to be in the same sentence, what
    // the relative said included («mi mamá dice que necesita cita»). Only another subject said in between («…me dijo que ustedes tienen…») cuts it.
    const string Relative = @"(?:mi|mis|nuestr[oa]s?) (?:(?:dos|tres|cuatro|cinco|\d) )?(?:papa|papi|papas|mama|mami|mamas|padres?|madre|espos[oa]s?|marido|mujer|senora|abuel(?:it)?[oa]s?|herman[oa]s?|ti[oa]s?|suegr[oa]s?|amig[oa]s?|vecin[oa]s?|jef[ea]|novi[oa]|pareja|cunad[oa]|prim[oa]|hij[oa]s?|hijastr[oa]s?|sobrin[oa]s?|niet[oa]s?)\b";
    [GeneratedRegex(@"\b(?:para|a|al) " + Relative + @"|\b(?:cita|citas|consulta|registr\w*|inscrib\w*|agend\w*|apunt\w*|anot\w*)\b[^.!?\n]{0,40}?\b" + Relative
        + @"|\b" + Relative + @"(?:(?!\b(?:usted|ustedes|uds?|yo|ellos|ellas)\b)[^.!?\n]){0,60}?\b(?:necesitan?|ocupan?|quieren?|quisieran?|desean?|requieren?|tienen?|le duelen?|les duelen?|estan?|andan?|se sienten?)\b")] private static partial Regex OtherSubject();
    [GeneratedRegex(@"^\W*(?:(?:no|nop|nel|para nada|no es urgente)(?:\W+gracias)?\W*)*$")] private static partial Regex PlainNo();
    [GeneratedRegex(@"[.,;:!?\n]|\b(?:y|e|pero|aunque|sino)\b")] private static partial Regex Clause();
    [GeneratedRegex(@"\b(?:no|sin|ni|tampoco)(?: (?:me|te|le|se|nos|les|lo|la|los|las|he|ha|has|han|hemos|habia|tengo|tiene|tienes|tenia|tuve|tuvo|siento|sentia|hay|esta|estoy|estaba|es|era|fue|un|una|el|ningun|ninguna|nada|de|mucho|mucha)){0,3} ?$")] private static partial Regex Negated();
    [GeneratedRegex(@"\bno se (?:me|le|te|nos) $")] private static partial Regex NoSe();
    [GeneratedRegex(@"^(?:duel|dolor|falt|cuest|aprieta|oprim)")] private static partial Regex NotReflexive();
    [GeneratedRegex(@"\bno (?:me |le |nos )?(?:ha|han) vuelto\b|\bno (?:me |le )?volvi[oa]\b")] private static partial Regex Recovered();
    [GeneratedRegex(@"^ ?(?:(?:[.,;:!\n]|\b(?:pero|y|e|aunque)\b) ?){0,3}(?:ahora |ahorita )?ya (?:(?:estoy|esta|estamos) bien|(?:me|se) (?:siento|siente) bien|se (?:me |le )paso|me recupere|se recupero)\b(?= ?(?:$|[.,;:!\n]|\b(?:y|pero|gracias|un poco)\b))")] private static partial Regex Recovers();
    [GeneratedRegex(@"\b(?:ayer|anoche|antier|anteayer)\b|\bhace (?:un|una|unos|unas|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|varios|varias|muchos|muchas|\d+) (?:dias?|semanas?|mes|meses|anos?)\b|\b(?:la semana|el mes|el ano) pasad[oa]\b|\bde (?:nin[oa]|chiquit[oa]|pequen[oa]|joven)\b|\bhace (?:mucho )?tiempo\b|\bel otro dia\b")] private static partial Regex Past();
    // E3: the closed list of time words inside 72 h that Past also reads («hoy», «esta mañana», «hace N horas» are never past). The far past
    // Past does not read («hace meses/años») stays as on main, the floor (TRI-17). ponytail: words, not hours; a real clock waits for the
    // patient's own time of injury.
    [GeneratedRegex(@"\b(?:ayer|anoche|antier|anteayer)\b|\bhace (?:un|dos|tres|[123]) dias?\b")] private static partial Regex RecentPast();
    [GeneratedRegex(@"\b(?:duele|duelen|doliendo|tengo|tiene|tienes|siento|siente|estoy|esta|estan|sigue|sigo|puedo|puede|va|voy|aprieta|ahogo|ahoga|falta|cuesta|sangra|sangro|sale|convulsiona|reacciona|despierta|respira|habla|da|dan|entra|duerme)\b")] private static partial Regex Present();
    [GeneratedRegex(@"\b(?:desde|todavia|aun|sigue|sigo|siguen|continua|ahora|ahorita|hoy|peor|mas|tambien|otra vez|de nuevo)\b|\bno (?:se )?(?:me |le )(?:ha )?quit\w*|\bno (?:ha )?despert\w*|\bno despierta\b")] private static partial Regex Ongoing();
    [GeneratedRegex(@"(?i)\b(?:otra|nueva)\s+receta\b|\bresurt\w*|\bse\s+me\s+(?:acab[oó]|termin[oó])\b|\brec[eé]t[ae]me\b|\brenovar\s+(?:la|mi)\s+receta\b")] private static partial Regex Refill();
    [GeneratedRegex(@"(?i)contactos?\s+de\s+emergencias?")] private static partial Regex EmergencyContact();
    [GeneratedRegex(@"(?i)\bemergencias?\s*:")] private static partial Regex EmergencyLabel();
    [GeneratedRegex(@"(?i)\bno\s+(?:es|se\s+trata\s+de|tengo|hay)\s+(?:una\s+|ninguna\s+)?emergencias?\b|\bninguna\s+emergencia\b|\bsin\s+emergencia\b")] private static partial Regex NotAnEmergency();
    [GeneratedRegex(@"(?i)\b(?:voy|vamos|procedo)\s+a\s+(?:derivar|transferir|pasar|comunicar)\w*|\b(?:te|lo|la|le)\s+(?:derivo|transfiero|paso|comunico|derivar[eé]|transferir[eé]|pasar[eé]|comunicar[eé])\b|\b(?:un|una)\s+(?:agente|asesor|asesora|persona|miembro del equipo)\s+(?:te|lo|la|le)\s+atender[aá]")] private static partial Regex Transfer();
    [GeneratedRegex(@"(?i)(?:https?://|www\.)\S+")] private static partial Regex Link();
    [GeneratedRegex(@"(?i)\b(?:anotad|apuntad)[oa]s?\b|\b(?:anot|apunt)é\b|\b(?:he|hemos)\s+(?:anotado|apuntado|tomado\s+nota)\b|\btomé\s+nota\b|\bdejé\s+(?:una\s+)?nota\b")] private static partial Regex Noted();
    [GeneratedRegex(@"[^.!?;\n]+[.!?;]*")] private static partial Regex Sentence();
    [GeneratedRegex(@"(?i)\b\d+(?:[.,]\d+)?\s*(?:mg|mcg|µg|g|ml|ui|gotas?|tabletas?|pastillas?|c[aá]psulas?|comprimidos?|ampollas?|cucharadas?)\b|\bcada\s+\d+\s*(?:horas?|hrs?|h|d[ií]as?)\b")] private static partial Regex Dose();
    [GeneratedRegex(@"(?i)\b(?:qued[oó]|est[aá]|ha\s+sido|ha\s+quedado|fue)\s+(?:ya\s+)?(?:confirmad|agendad|reprogramad|cancelad|reservad|programad)[ao]\b|\b(?:he|hemos)\s+(?:confirmado|agendado|reprogramado|cancelado|reservado)\b|\b(?:cancel|agend|reprogram|reserv)é\b")] private static partial Regex Done();
    [GeneratedRegex(@"(?i)^\W*(s[ií]|sip|claro|correcto|afirmativo|as[ií] es|ok|okay|dale|de acuerdo|confirmo|conf[ií]rm[ae]la|conf[ií]rmalo|confirmar)\b")] private static partial Regex Yes();
    [GeneratedRegex(@"(?i)\b([01]?\d|2[0-3]):([0-5]\d)(?:\s*([ap])\.?\s?m\b)?")] private static partial Regex Time();
    [GeneratedRegex(@"(?i)^\W*(?:hola|holi|buenas|buen\s+d[ií]a|buenos\s+d[ií]as|buenas\s+tardes|buenas\s+noches|saludos|hi|hello)(?:\W+(?:buenas|buen\s+d[ií]a|buenos\s+d[ií]as|buenas\s+tardes|buenas\s+noches))?\W*$")] private static partial Regex Greeting();
    [GeneratedRegex(@"^CITA (\S{1,40}) ([0-9a-fA-F-]{36}) (\d{1,3})(?: (.{1,60}))?$")] private static partial Regex Slot();
    [GeneratedRegex(@"^VER (\d{4}-\d{2}-\d{2}) ([0-9a-fA-F-]{36}|[*+?]) ([MT?])$")] private static partial Regex Guide();
    [GeneratedRegex(@"(?i)\b(?:en|por|a)\s+la\s+tarde\b|\bde\s+tarde\b")] private static partial Regex BandTarde();
    [GeneratedRegex(@"(?i)\b(?:en|por)\s+la\s+ma[ñn]ana\b|\btemprano\b")] private static partial Regex BandManana();
    [GeneratedRegex(@"^(VERCITA|CANCELAR|MOVER) ([0-9a-fA-F-]{36})(?: (\S{1,40}) ([0-9a-fA-F-]{36}) (\d{1,3})(?: (.{1,60}))?)?$")] private static partial Regex Appointment();
    // ponytail: the closed list of relatives people actually name; «para una amiga de mi tía» is left to the prompt and the evals.
    [GeneratedRegex(@"(?i)\b(?:registr|inscrib|ag[eé]nd|cita|apunt|anot)\w*\b.{0,40}?\b(?:a|para|de)\s+(?:mi|mis|nuestr[oa])\s+(?:pap[aá]|mam[aá]|padres?|madre|espos[oa]|marido|mujer|hij[oa]s?|herman[oa]|abuel[oa]|t[ií][oa]|novi[oa]|pareja|suegr[oa]|niet[oa]|sobrin[oa]|amig[oa]|vecin[oa]|jef[ea]|beb[eé]|ni[ñn][oa])\b")] private static partial Regex Other();
    [GeneratedRegex(@"(?i)\b(?:mi|mis|nuestr[oa]s?)\s+(?:hij(?:it)?[oa]s?|ni[ñn](?:it)?[oa]s?|beb[eé]s?|pequeñ(?:it)?[oa]s?)\b")] private static partial Regex Child();
    [GeneratedRegex(@"[^\p{L}\p{M} .'-]")] private static partial Regex Unsafe();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\d+(?:[.,]\d+)*")] private static partial Regex Number();
    // Four shapes: the sign or «USD» in front; the currency word behind; the sign behind («40$», unless it opens the next figure); a percentage.
    // «mil» and «millones» ride along so that Figure can refuse them.
    [GeneratedRegex(@"(?i)(?:\$|\bUSD)\s?\d[\d.,]*(?:\s*(?:mil|mill[oó]n(?:es)?)\b)?|\b\d[\d.,]*\s*(?:(?:mil|mill[oó]n(?:es)?)\s+(?:de\s+)?)?(?:d[oó]lar(?:es)?|dollars?|usd)\b|\b\d+(?:[.,]\d+)*\s?\$(?!\s?\d)|\b\d[\d.,]*\s?(?:%|(?:por\s?ciento|pct)\b)")] private static partial Regex Money();
}
