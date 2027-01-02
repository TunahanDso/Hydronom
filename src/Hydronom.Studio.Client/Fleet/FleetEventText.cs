using System.Text.RegularExpressions;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>
/// Says the messages of the vehicles and of the operation in the language of the operator. A message without a translation stays as it was reported,
/// and the record always keeps the original.
/// </summary>
public static class FleetEventText
{
    private const string Task = @"([\w-]+:[\w#-]+)", Number = @"(-?\d+(?:\.\d+)?)", Who = @"([^\s,]+)";
    private static readonly (Regex Pattern, string Key)[] Known = [.. new (string, string)[]
    {
        ($"^acoustic ask {Who} {Number}$", "acoustic.ask"),
        ($"^acoustic answer {Who} {Number}$", "acoustic.answer"),
        ($"^acoustic received {Who} {Number}$", "acoustic.received"),
        ($"^acoustic expired {Who} {Number}$", "acoustic.expired"),
        ($"^acoustic superseded {Who} {Number}$", "acoustic.superseded"),
        ($"^position fix from {Who}: accepted innovation {Number} m.*$", "fix"), ($"^position fix from {Who}: FIX_OUTSIDE_GATE innovation {Number} m.*$", "fixRefused"),
        ($@"^{Task} r\d+ goes to {Who}$", "offered"), ($@"^order {Task} r\d+: accepted$", "order"), ($@"^order {Task} r\d+: refused, {Who}$", "orderRefused"), ($"^{Who} takes {Task}$", "takes"), ($"^{Who} refuses {Task}: {Who}$", "refuses"),
        ($@"^found \S+ at \({Number},{Number}\) with {Who}$", "found"), ($@"^learned of \S+ at \({Number},{Number}\) from {Who}$", "learned"), ($@"^(.+) found a mark at \({Number}, {Number}\)$", "mark"),
        ($"^new task {Task} for ([a-z_]+)$", "newTask"), ($"^new task {Task} for ([a-z_]+) after {Task}$", "newTaskAfter"), ($"^judged {Task}: ([a-z]+) with log odds {Number}$", "judged"),
        ($@"^task {Task} ended: (\w+) {Who}$", "taskEnded"), ($"^{Who} completed {Task}: {Who}$", "completed"), ($@"^(M\d+): (\w+)$", "verdict"), ($@"^(M\d+): Inspected, ([\w-]+)$", "inspected"),
        ($@"^sees an uncharted obstacle at \({Number},{Number}\), radius {Number} m, with {Who}$", "uncharted"), ($"^conflict with {Who} in {Number} s at {Number} m, gives way$", "givesWay"), ($"^conflict with {Who} in {Number} s at {Number} m, keeps its way$", "keepsWay"),
        ($"^moves aside for {Who}: {Number} s to the closest point$", "movesAside"), ($"^clear of {Who}$", "clear"), ($"^twin: {Who} in {Number} s at {Number} m, goes on with {Number} % of the speed: {Number} m$", "twin"),
        ($"^no sign of {Who} for {Number} s$", "noSign"), ($"^{Who} is heard again$", "heard"), ($"^{Task} is free again: {Who} is lost$", "free"), ($"^{Who} never stopped working on {Task} and keeps it$", "keeps"),
        ($@"^(\w+) begins for {Who}$", "beginsFor"), (@"^(\w+) begins$", "begins"), (@"^(\w+) ends$", "ends"), ($@"^{Who} joins with .+, {Number} %$", "joins"), (@"^(\w+)$", "word"),
        ($@"^(\w+): {Number} inspected, {Number} false, {Number} open$", "finished"), (@"^declared (\w+)$", "declared"), (@"^declared (\w+); not met: (.+)$", "declaredNotMet"), ($"^everybody returns: {Who}$", "recall"), ($"^{Task} gave no clear answer and is repeated$", "repeated"),
        ($"^{Who} does not answer the order {Task}$", "noAnswer"), ($"^no contact for {Number} s: comes up to reconnect$", "reconnects"), ("^contact is back$", "back"), ($"^no contact for {Number} s without a task: returns$", "returns"),
        ($@"^warned by {Who} of an obstacle at \({Number},{Number}\), radius {Number} m$", "warned"), ($"^asks {Who} for help: position known to {Number} m$", "asksHelp"), ($"^{Who} comes to help, {Number} s$", "comesToHelp"),
        ($"^goes to help {Who}: {Number} m$", "goesToHelp"), ($"^position is good again, {Number} m, after asking {Who}$", "goodAgain"),
        ($"^position by {Who} on the chart: accepted innovation {Number} m, std {Number} to {Number} m$", "chartFix"), ($"^position by {Who} on the chart: {Who} innovation {Number} m, std {Number} to {Number} m$", "chartFixRefused"), ($@"^begins {Task} r\d+ by itself, authorized until {Number} s$", "beginsItself"),
        ($@"^{Task} r\d+ is reserved for {Who} after {Task}$", "reservedFor"), ($"^{Who} may begin {Task} by itself until {Number} s$", "mayBegin"), ($"^{Who} began {Task} under its authority$", "beganUnder"),
        ("^sensor data without a pose dropped$", "dropped"), (@"^thruster (\w+) failed$", "thrusterFailed"), (@"^thruster (\w+) works again$", "thrusterWorks"), ($@"^{Who} and {Who}, {Number} m at \(.*\)$", "near")
    }.Select(p => (new Regex(p.Item1, RegexOptions.CultureInvariant | RegexOptions.Compiled), "fleet.text." + p.Item2))];

    /// <summary>Messages that come every few seconds and tell an operator nothing new.</summary>
    public static bool IsRoutine(FleetEventV1 e, FleetSceneV1? scene = null) => scene?.Basin is not null && ReliefText.IsRoutine(e) || e.Kind is "offered" or "accepted" or "message" || e.Kind == "vehicle" && (e.Text.StartsWith("position fix", StringComparison.Ordinal) && e.Text.Contains("accepted", StringComparison.Ordinal)
        || e.Text.StartsWith("task ", StringComparison.Ordinal) || e.Text.StartsWith("acoustic ", StringComparison.Ordinal) || e.Text.StartsWith("learned of", StringComparison.Ordinal));

    public static string Of(string message, FleetSceneV1 scene, Localizer text)
    {
        foreach (var (pattern, key) in Known)
        {
            var m = pattern.Match(message);
            if (!m.Success || text.Find(key) is null) continue;
            return text.Format(key, [.. m.Groups.Cast<Group>().Skip(1).Select(g => (object)Word(g.Value, scene, text))]);
        }
        return message;
    }

    private static string Word(string word, FleetSceneV1 scene, Localizer text)
    {
        if (Regex.IsMatch(word, @"^-?\d")) return word;
        string[] id = word.Split(':');
        if (id.Length == 2 && text.Find("fleet.kind." + id[0]) is not null) return FleetViewModel.TaskName(word, text);
        if (word.Contains(", ", StringComparison.Ordinal)) return string.Join(", ", word.Split(", ").Select(w => Word(w, scene, text)));
        if (id.Length <= 2 && text.Find("fleet.criterion." + id[0]) is { } criterion) return id.Length < 2 ? criterion : $"{criterion} {Word(id[1], scene, text)}";
        string name = word.Replace("contact:", "").Replace("ais-", "");
        if (scene.Vehicles.FirstOrDefault(v => v.Id == name || name.StartsWith(v.Id + "/", StringComparison.Ordinal)) is { } vehicle) return vehicle.Name + name[vehicle.Id.Length..].Replace('/', ' ');
        return text.Find("fleet.word." + name) ?? text.Find("fleet.outcome." + name) ?? text.Find("fleet.phase." + name) ?? text.Find("fleet.object." + name) ?? name;
    }
}
