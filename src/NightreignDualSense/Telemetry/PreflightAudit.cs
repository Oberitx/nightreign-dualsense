using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NightreignDualSense.Telemetry;

internal sealed record PreflightResult(bool Allow, string Report);

internal static class PreflightAudit
{
    private static string Str(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static long Num(JsonNode? value) => value is JsonValue v && v.TryGetValue<long>(out var n) ? n : -1;
    private static string Token(JsonNode? value) =>
        Str(value) is { Length: > 0 and < 70 } s && s.All(char.IsAsciiLetter) ? s : "Unknown";
    private static bool Static(JsonNode? field) => Str(field?["evidence"]) == "staticCandidate";
    private static string Verdict(bool ok) => ok ? "PASS" : "FAIL";

    public static PreflightResult Assess(IEnumerable<string> lines, int? exit)
    {
        string code = exit?.ToString() ?? "Unknown";
        try
        {
            return Read(lines, exit, code);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or InvalidDataException)
        {
            return new(false, $"STOP classification-dependent capture. Invalid telemetry. Process=FAIL exit={code}");
        }
    }

    private static PreflightResult Read(IEnumerable<string> lines, int? exit, string code)
    {
        var groups = new Dictionary<string, (int Count, long First, long Last)>();
        string[] hands = ["mainHand", "offHand"];
        string[] actions = ["requests", "actionFlags", "throwCounter", "flask", "mainBoltLoading", "offBoltLoading", "animationEnd",
            "hitStop", "magicState", "timeAct", "swordArts", "hero", "skill"];
        string[] holds = ["holdTriSec", "holdSkillSec", "holdUltSec"];
        var holdCounts = new int[holds.Length];
        var counts = new int[actions.Length];
        var present = new int[2];
        List<long> times = [], work = [];
        long seq = 0, previous = -1, rate = 0;
        string session = "";
        int gaps = 0;
        bool finished = false, consistent = true, disk = false, workValid = true;
        string reason = "missing", terminal = "Unknown";

        void Group(string key)
        {
            var g = groups.GetValueOrDefault(key);
            groups[key] = (g.Count + 1, g.Count == 0 ? seq : g.First, seq);
        }

        void Hand(JsonNode? equipment, JsonNode? classes, int i)
        {
            string key = hands[i];
            var status = equipment?[key + "Status"];
            var field = classes?[key];
            long id = Num(equipment?[key + "Id"]);
            bool equipped = Static(status) && Str(status?["state"]) == "present" && id is >= 0 and <= 0x0ffffffe
                && Num(status?["selectedSlot"]) is >= 0 and < 3 && status?["reason"] == null && equipment?["reason"] == null;
            bool empty = Static(status) && Str(status?["state"]) == "empty"
                && equipment is JsonObject obj && obj.ContainsKey(key + "Id") && obj[key + "Id"] is null;
            Group($"{key}.equipment=" + (equipped ? "present" : empty ? "empty" : status == null ? "missing" : "unknown"));

            string state = Str(field?["state"]);
            string outcome;
            if (state == "" || status == null || Str(status["state"]) == "" || equipment is not JsonObject e || !e.ContainsKey(key + "Id"))
                outcome = "missing";
            else if (state == "empty" && empty)
                outcome = "empty";
            else if (state == "unknown")
                outcome = "unknown";
            else if (state == "present" && equipped && Static(equipment) && Static(field) && field!["reason"] == null
                && Num(field["baseWeaponId"]) == id / 100 * 100 && Num(field["wepType"]) is >= 0 and <= ushort.MaxValue
                && Num(field["motionCategory"]) is >= 0 and <= byte.MaxValue
                && WeaponClassReader.WeaponCategoryName((ushort)Num(field["wepType"])) is string category
                && Str(field["category"]) == category
                && classes?["failures"] is null or JsonArray { Count: 0 })
            {
                outcome = "present";
                present[i]++;
            }
            else
                outcome = "missingOrInconsistent";
            Group($"{key}.class={outcome}");
            if (outcome is not ("present" or "empty"))
                Group($"{key}.reason={Token(field?["reason"] ?? status?["reason"])}");
        }

        foreach (string line in lines)
        {
            if (finished || line.Length is 0 or > 65536 || seq > 216002)
                throw new InvalidDataException();
            var row = JsonNode.Parse(line)?.AsObject() ?? throw new InvalidDataException();
            string kind = Str(row["kind"]);
            if (kind == "diagnostic")
                return new(false, $"STOP classification-dependent capture. Process=FAIL exit={code} gate={Token(row["stage"])}/{Token(row["issue"])}");
            long us = Num(row["elapsedUs"]);
            consistent &= Num(row["seq"]) == seq && us >= previous && us is >= 0 and <= 3_600_000_000;
            previous = us;
            if (seq == 0)
            {
                session = Str(row["session"]);
                rate = Num(row["rateHz"]);
                if (kind != "start" || Str(row["schema"]) != TelemetryCommand.Schema || row.ContainsKey("format")
                    || !Guid.TryParseExact(session, "N", out _) || us != 0 || rate is not (60 or 120)
                    || Str(row["source"]) != "windowsReadOnly" || !Static(row)
                    || !DateTimeOffset.TryParse(Str(row["startedUtc"]), out _))
                    throw new InvalidDataException();
                disk = Str(row["extensions"]?["weaponClasses"]) == "diskVerified";
            }
            else
            {
                consistent &= Str(row["session"]) == session;
                switch (kind)
                {
                    case "sample":
                        consistent &= Num(row["epoch"]) == gaps && us > 0 && (times.Count == 0 || us > times[^1]);
                        times.Add(us);
                        long costUs = Num(row["sampleWorkUs"]);
                        workValid &= costUs >= 0 && costUs <= us;
                        work.Add(costUs);
                        var equipment = row["equipment"];
                        var classes = equipment?["weaponClasses"];
                        Hand(equipment, classes, 0);
                        Hand(equipment, classes, 1);
                        if (classes?["failures"] is JsonArray failures)
                            foreach (var f in failures)
                            {
                                string site = Num(f?["vtableRva"]) == 0x32ec910 && Num(f?["slotOffset"]) == 8
                                    ? "FileType+8" : "other";
                                Group($"{site} {Token(f?["reason"])} slotObservation={Token(f?["slotObservation"])}");
                            }
                        var a = row["actionCandidates"];
                        var requests = a?["requests"];
                        if (Static(requests))
                            for (int i = 0; i < holds.Length; i++)
                                if (requests?[holds[i]] is JsonValue v && v.TryGetValue<float>(out var seconds)
                                    && seconds is >= 0 and <= 3600)
                                    holdCounts[i]++;
                        for (int i = 0; i < actions.Length; i++)
                        {
                            var field = i is 4 or 5 ? a?["boltLoading"]?[hands[i - 4]] : a?[actions[i]];
                            if (Static(field))
                                counts[i]++;
                            else
                                Group($"{actions[i]}.reason=" + (field == null ? "missing" : Token(field["reason"])));
                        }
                        break;
                    case "discontinuity":
                        gaps++;
                        Group($"gap={Token(row["issue"])}");
                        break;
                    case "end":
                        finished = true;
                        reason = Token(row["reason"]);
                        terminal = Token(row["terminalIssue"]);
                        consistent &= Num(row["validSamples"]) == times.Count && Num(row["discontinuities"]) == gaps;
                        break;
                    default:
                        throw new InvalidDataException();
                }
            }
            seq++;
        }

        int n = times.Count;
        bool complete = finished && consistent && gaps == 0 && reason == "duration" && terminal == "none" && n > 0;
        bool fast = rate == 120;
        int minimum = fast ? 552 : 276;
        var intervals = times.Zip(times.Skip(1), (x, y) => y - x).Skip(2).Order().ToArray();
        var works = work.Skip(2).Order().ToArray();
        static long Q(long[] sorted, int p) => sorted.Length == 0 ? -1 : sorted[(sorted.Length * p + 99) / 100 - 1];
        long p95 = Q(intervals, 95), p99 = Q(intervals, 99), max = Q(intervals, 100), cost = Q(works, 95);
        bool timing = n >= minimum && intervals[0] > 0 && workValid && p95 <= (fast ? 12500 : 25000)
            && p99 <= (fast ? 16700 : 33400) && max <= (fast ? 33400 : 66700) && cost <= (fast ? 4200 : 8400);
        int threshold = (95 * n + 99) / 100;
        bool classified = n > 0 && present.All(value => value >= threshold);
        bool allow = complete && exit == 0 && timing && disk && classified;
        var log = new StringBuilder();
        log.AppendLine(allow ? "PASS classification-dependent capture." : "STOP classification-dependent capture.");
        log.AppendLine($"Timing={Verdict(timing)} rateHz={rate} samples={n} minimum={minimum} intervalUs(p95,p99,max)={p95},{p99},{max} workP95Us={cost}");
        log.AppendLine($"Process={Verdict(complete)} end={reason} terminal={terminal} gaps={gaps} exit={code}");
        log.AppendLine($"Classification={Verdict(classified)} weaponDisk={Verdict(disk)} minimum95={threshold}");
        void Coverage(string label, int count) =>
            log.AppendLine($"{label} {count}/{n} {100d * count / Math.Max(1, n):F2}% {Verdict(n > 0 && count >= threshold)}");
        for (int i = 0; i < hands.Length; i++)
        {
            string key = hands[i];
            Coverage(key, present[i]);
            int Count(string state) => groups.GetValueOrDefault($"{key}.class={state}").Count;
            log.AppendLine($"{key} present={present[i]} empty={Count("empty")} unknown={Count("unknown")} "
                + $"missing={Count("missing")} missingOrInconsistent={Count("missingOrInconsistent")}");
        }
        for (int i = 0; i < actions.Length; i++)
            Coverage(actions[i], counts[i]);
        for (int i = 0; i < holds.Length; i++)
            Coverage(holds[i], holdCounts[i]);
        foreach (var (key, g) in groups)
            log.AppendLine($"{key} count={g.Count} seq={g.First}..{g.Last}");
        if (!classified || !disk)
            log.AppendLine("Check equipment and classification evidence. Lowering the rate cannot validate missing classes.");
        else if (!timing && fast && complete && exit == 0)
            log.AppendLine("Retest at 60 Hz.");
        return new(allow, log.ToString());
    }
}
