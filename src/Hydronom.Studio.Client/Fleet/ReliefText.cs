using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>
/// Says the names, reasons and messages of a rescue in the language of the operator. Each sentence is made from the type and the content of a message that stands in the
/// record; a code without a translation stays as it is.
/// </summary>
public static class ReliefText
{
    private static readonly (string Prefix, string Kind)[] Names = [("tara-", "sweep"), ("bul-", "search"), ("ulastir-", "deliver"), ("olc-", "sound"), ("don-", "return"), ("role-", "relay")];

    public static string Place(string id, FleetSceneV1? scene, Localizer text)
    {
        if (scene?.Basin is { } b)
        {
            if (Array.Find(b.Places, p => p.Id == id) is { } place) return place.Name;
            if (Array.Find(b.Bridges, p => p.Id == id) is { } bridge) return bridge.Name;
        }
        if (Array.Find(scene?.Vehicles ?? [], v => v.Id == id) is { } vehicle) return vehicle.Name;
        if (id == "GROUND") return text["fleet.source.operation"];
        int cut = id.LastIndexOf('-');
        if (cut > 0 && int.TryParse(id[(cut + 1)..], out int mark) && Array.Exists(scene?.Vehicles ?? [], v => v.Id == id[..cut])) return text.Format("fleet.case.mark", mark);
        return cut > 0 && int.TryParse(id[(cut + 1)..], out int n) && text.Find("fleet.case." + id[..cut]) is { } known ? $"{known} {n}" : text.Find("fleet.person." + id) ?? id;
    }

    /// <summary>The name of a request. Null when the id is none of a rescue.</summary>
    public static string? Call(string id, FleetSceneV1? scene, Localizer text)
    {
        foreach (var (prefix, kind) in Names)
            if (id.StartsWith(prefix, StringComparison.Ordinal)) return text.Format("fleet.call." + kind, Place(id[prefix.Length..], scene, text));
        foreach (var (middle, kind) in new[] { ("-enerji-", "charge"), ("-kesif-", "scout") })
            if (id.IndexOf(middle, StringComparison.Ordinal) is > 0 and var at) return text.Format("fleet.call." + kind, Place(id[..at], scene, text)) + " " + id[(at + middle.Length)..];
        return null;
    }

    /// <summary>A reason as a few words. Figures in a code belong to the record and are left out, except for an energy that does not suffice.</summary>
    public static string Reason(string code, FleetSceneV1? scene, Localizer text)
    {
        if (code.Length == 0) return "";
        string[] parts = code.Split(' ');
        if (parts is ["by", var by]) return Place(by, scene, text);
        if (parts.Length > 1)
        {
            // The station writes down who refused and why: cf-mavera:BUSY cf-arazi:NO_WAY.
            if (parts.All(p => p.Contains(':'))) return string.Join(" · ", parts.Select(p => p.Split(':', 2)).Select(p => $"{Place(p[0], scene, text)}: {Reason(p[1], scene, text)}"));
            return string.Join(", ", parts.Select(p => Reason(p, scene, text)));
        }
        if (text.Find("fleet.talk.why." + code) is { } said) return said;
        if (Regex.Match(code, @"^ENERGY_(\d+)_NEEDS_(\d+)$") is { Success: true } e) return text.Format("fleet.why.energy", e.Groups[1].Value, e.Groups[2].Value);
        if (Regex.Match(code, @"^CHARGES_FOR_IT_(\d+)_NEEDS_(\d+)$") is { Success: true } charge) return text.Format("fleet.why.chargesForIt", charge.Groups[1].Value, charge.Groups[2].Value);
        if (Regex.Match(code, @"^HAS_(-?\d+)_NEEDS_(\d+)$") is { Success: true } has) return text.Format("fleet.why.energy", has.Groups[1].Value, has.Groups[2].Value);
        foreach (string head in new[] { "AFTER_", "MEETS_", "LEFT_FOR_", "REFUSED_", "DONE_BY_", "GUEST_WENT_", "LOCAL_", "CANNOT_" })
            if (code.StartsWith(head, StringComparison.Ordinal) && text.Find("fleet.why." + head.TrimEnd('_')) is not null)
            {
                string rest = code[head.Length..];
                return text.Format("fleet.why." + head.TrimEnd('_'), Call(rest, scene, text) ?? (Place(rest, scene, text) is var place && place != rest ? place : Reason(rest, scene, text)));
            }
        return text.Find("fleet.why." + code) ?? text.Find("fleet.activity." + code) ?? text.Find("fleet.task." + code) ?? code;
    }

    public static string State(string state, Localizer text) => text.Find("fleet.support." + state) ?? state;

    public static bool IsRescue(string type) => type is "SupportCall" or "SupportOffer" or "SupportAward" or "SupportAnswer" or "SupportUpdate" or "SupportCancel" or "SupportReceipt" or "PersonReport" or "WayNotice" or "BasinBulletin" or "DeckRequest" or "DeckBeacon";
    public static readonly string[] Types = ["SupportCall", "SupportOffer", "SupportAward", "SupportAnswer", "SupportUpdate", "SupportCancel", "SupportReceipt", "PersonReport", "WayNotice", "BasinBulletin", "DeckRequest", "DeckBeacon"];

    /// <summary>What a message says. Null when its content is not in the record.</summary>
    public static string? Words(FleetTalkV1 talk, FleetSceneV1 scene, Localizer text)
    {
        if (!IsRescue(talk.Type) || talk.AidPayload is not { Length: > 0 } payload) return null;
        try
        {
            using var content = JsonDocument.Parse(payload);
            var m = content.RootElement;
            string S(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            double N(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
            bool B(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            string Of(string id) => Call(id, scene, text) ?? id;
            string R(string name = "Reason") => Reason(S(name), scene, text);
            string At() => Near(N("X"), N("Y"), scene);
            string Say(string key, params object?[] values) => text.Find("fleet.say." + key) is null ? "" : text.Format("fleet.say." + key, values);
            string call = Of(S("CallId"));
            return talk.Type switch
            {
                "SupportCall" => Say("call." + S("Kind"), call, At(), N("Urgency")) is { Length: > 0 } special ? special : Say("call", call, At(), N("Urgency")),
                "SupportOffer" => S("Reason").Length > 0 ? Say("offer.no", call, R()) : Say("offer", call, N("ArrivesInS"), N("EnergyWh"), N("ReserveAfterWh")),
                "SupportAward" => m.TryGetProperty("Call", out var given) ? Say("award", Of(given.GetProperty("CallId").GetString()!)) : null,
                "SupportAnswer" => B("Accepted") ? Say("answer", call) : Say("answer.no", call, R()),
                "SupportUpdate" => (talk.Verdict ?? "") switch
                {
                    "EnRoute" => Say("onTheWay", call, N("ArrivesInS")),
                    "Completed" => Say("done", call, R()),
                    "Failed" or "Cancelled" or "Rejected" or "Expired" => Say("failed", call, R()),
                    var state => Say("working", call, State(state, text), R())
                },
                "SupportCancel" => Say("cancel", call, R()),
                "SupportReceipt" => Say("receipt", call),
                "PersonReport" => B("Supplied") ? Say("supplied", At()) : Say("person", At(), N("StdM"), text.Find("fleet.word." + S("Sensor")) ?? S("Sensor"), N("LogRatio") < 0 ? text["fleet.say.doubt"] : ""),
                "WayNotice" => Say("way." + S("Kind"), At(), text.Find("fleet.medium." + S("For")) ?? S("For"), N("WidthM")),
                "BasinBulletin" => Say("bulletin", N("RiseM"), N("RainMmPerHour")),
                "DeckRequest" => Say("deck." + S("Want"), N("OffM"), N("StoredWh"), N("NeedWh")),
                "DeckBeacon" => Say("boat." + S("State"), N("GivenWh"), R()),
                _ => null
            } is { Length: > 0 } words ? words : null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>A place by the nearest name within 180 m, otherwise by its figures.</summary>
    public static string Near(double x, double y, FleetSceneV1 scene)
    {
        string figures = string.Create(CultureInfo.InvariantCulture, $"({x:F0}, {y:F0})");
        return scene.Basin?.Places.Select(p => (p.Name, D: Math.Sqrt(Math.Pow(p.X - x, 2) + Math.Pow(p.Y - y, 2)))).Where(p => p.D < 180).OrderBy(p => p.D).Select(p => p.Name).FirstOrDefault() is { } name ? $"{name} {figures}" : figures;
    }

    // ---- Events ----

    private static readonly Regex Declines = new(@"^declines ([\w-]+): (\S+)$"), Offers = new(@"^offers ([\w-]+) to (\S+): (-?[\d.]+) s, (-?[\d.]+) Wh$"), Ended = new(@"^task ([\w-]+) ended: (\w+) (.+)$"),
        Knows = new(@"^knows of ([\w-]+) for (\w+) at \((-?\d+),(-?\d+)\) from (\S+)$"), Sees = new(@"^sees somebody or something at \((-?\d+),(-?\d+)\) with (\S+)$"),
        Water = new(@"^only (-?[\d.]+) m of water below the keel.* at \((-?\d+),(-?\d+)\)"), Step = new(@"^(\w+) r(\d+) ?(\S*) ?(.*)$"), Supplies = new(@"^(\S+) handed a kit over at ([\d.]+) m for (\S+)$"),
        Located = new(@"^at \((-?[\d.]+),(-?[\d.]+)\) ±([\d.]+) m by (\S+)$"), Way = new(@"^([\w-]+) for (\w+) at \((-?[\d.]+),(-?[\d.]+)\), seen by (\S+)$"), Deck = new(@"^(Contact|Left|Clamped|Released|Slipped|Fell|ChargeBegin|ChargeEnd)(?: on (\S+))?\b.*?: ([\d.]+) m off the middle(?:.*?([\d.]+) Wh over all)?"),
        Served = new(@"^(\d+) served, (\d+) without anybody, (\d+) not reached$");

    /// <summary>Many lines of a rescue repeat what everybody knows already. They stay in the record and in the tables of a request.</summary>
    public static bool IsRoutine(FleetEventV1 e) => e.Kind is "refusal" or "offer" or "way" or "call-known" or "message" || e.Kind == "support" && !(e.Text.StartsWith("Accepted", StringComparison.Ordinal) || e.Text.StartsWith("Completed", StringComparison.Ordinal)
            || e.Text.StartsWith("Failed", StringComparison.Ordinal) || e.Text.StartsWith("Reassigned", StringComparison.Ordinal))
        || e.Kind == "vehicle" && (e.Text.StartsWith("declines ", StringComparison.Ordinal) || e.Text.StartsWith("offers ", StringComparison.Ordinal) || e.Text.StartsWith("dock ", StringComparison.Ordinal) || e.Text.StartsWith("knows of ", StringComparison.Ordinal)
            || e.Text.StartsWith("sensor data ", StringComparison.Ordinal) || e.Text.StartsWith("moves aside", StringComparison.Ordinal) || e.Text.StartsWith("clear of ", StringComparison.Ordinal) || e.Text.StartsWith("conflict with contact", StringComparison.Ordinal));

    /// <summary>An event of a rescue in the language of the operator, or null when it is another one.</summary>
    public static string? Event(FleetEventV1 e, FleetSceneV1 scene, Localizer text)
    {
        if (scene.Basin is null) return null;
        string Name(string id) => Call(id, scene, text) ?? Place(id, scene, text);
        string At(Group x, Group y) => Near(double.Parse(x.Value, CultureInfo.InvariantCulture), double.Parse(y.Value, CultureInfo.InvariantCulture), scene);
        string Medium(string m) => text.Find("fleet.medium." + m) ?? m;
        string? Put(string key, params object?[] values) => text.Find("fleet.tell." + key) is null ? null : text.Format("fleet.tell." + key, values);
        Match m;
        switch (e.Kind)
        {
            case "support" when (m = Step.Match(e.Text)).Success:
                string who = m.Groups[3].Value, why = Array.Exists(scene.Vehicles, v => v.Id == who) ? m.Groups[4].Value : (m.Groups[3].Value + " " + m.Groups[4].Value).Trim();
                string helper = Array.Exists(scene.Vehicles, v => v.Id == who) ? Place(who, scene, text) + " · " : "";
                return $"{Name(e.Subject)} · {helper}{State(m.Groups[1].Value, text)}{(why.Length > 0 ? " · " + Reason(why, scene, text) : "")}";
            case "call": return $"{Name(e.Subject)} · {e.Text[(e.Text.IndexOf(": ", StringComparison.Ordinal) + 2)..]}";
            case "located" when (m = Located.Match(e.Text)).Success: return Put("located", Name(e.Subject), At(m.Groups[1], m.Groups[2]), m.Groups[3].Value, Name(m.Groups[4].Value));
            case "way" when (m = Way.Match(e.Text)).Success: return Put("way", At(m.Groups[3], m.Groups[4]), text.Find("fleet.way." + m.Groups[1].Value) ?? m.Groups[1].Value, Medium(m.Groups[2].Value), Name(m.Groups[5].Value));
            case "case-closed": return $"{Name(e.Subject)} · {text.Find("fleet.status." + e.Text.Split(':')[0]) ?? e.Text}";
            case "case-followed": return Put("followed", Name(e.Subject));
            case "recall": return Put("recall", Name(e.Subject));
            case "supplied" when (m = Supplies.Match(e.Text)).Success: return Put("supplied", Name(m.Groups[1].Value), Name(e.Subject), m.Groups[2].Value);
            case "deck" when (m = Deck.Match(e.Text)).Success: return Put("deck." + m.Groups[1].Value, Name(e.Subject), m.Groups[3].Value, m.Groups[2].Success ? Name(m.Groups[2].Value.TrimEnd(':')) : "", m.Groups[4].Value);
            case "charge-begin" or "charge-end": return Put(e.Kind, Name(e.Subject));
            case "event" or "event-end": return $"{World(e.Subject, scene, text)}{(e.Kind == "event-end" ? " · " + text["fleet.tell.over"] : "")}";
            case "phase": return Put("phase", text.Find("fleet.phase." + e.Subject) ?? e.Subject);
            case "outcome" when (m = Served.Match(e.Text)).Success: return Put("outcome", m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
            case "vehicle":
                if ((m = Declines.Match(e.Text)).Success) return Put("declines", Name(m.Groups[1].Value), Reason(m.Groups[2].Value, scene, text));
                if ((m = Offers.Match(e.Text)).Success) return Put("offers", Name(m.Groups[1].Value), m.Groups[3].Value, m.Groups[4].Value);
                if ((m = Ended.Match(e.Text)).Success && Call(m.Groups[1].Value, scene, text) is { } task) return $"{task} · {State(m.Groups[2].Value, text)} · {Reason(m.Groups[3].Value, scene, text)}";
                if ((m = Knows.Match(e.Text)).Success) return Put("way", At(m.Groups[3], m.Groups[4]), text.Find("fleet.way." + m.Groups[1].Value) ?? m.Groups[1].Value, Medium(m.Groups[2].Value), Name(m.Groups[5].Value));
                if ((m = Sees.Match(e.Text)).Success) return Put("sees", At(m.Groups[1], m.Groups[2]), text.Find("fleet.word." + m.Groups[3].Value) ?? m.Groups[3].Value);
                if ((m = Water.Match(e.Text)).Success) return Put("shallow", m.Groups[1].Value, At(m.Groups[2], m.Groups[3]));
                return null;
            default: return null;
        }
    }

    /// <summary>Something that happens in the world, by its id: sis, heyelan-2, tas-kopru-down.</summary>
    public static string World(string id, FleetSceneV1? scene, Localizer text)
    {
        if (text.Find("fleet.world." + id) is { } known) return known;
        if (id.EndsWith("-down", StringComparison.Ordinal)) return text.Format("fleet.world.bridgeDown", Place(id[..^5], scene, text));
        if (id.Split('-') is [var what, var of, ..] && text.Find("fleet.world." + what) is { } named) return int.TryParse(of, out _) ? $"{named} {of}" : $"{named} · {scene?.Vehicles.FirstOrDefault(v => v.Id.EndsWith("-" + of, StringComparison.Ordinal))?.Name ?? of}";
        return id;
    }
}
