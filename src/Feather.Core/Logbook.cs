using System.Diagnostics.Eventing.Reader;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace Feather.Core;

public enum Ending { Unknown, Fine, Crashed }

/// <summary>One run of the sim, as Feather saw it. Times are UTC.</summary>
public sealed class Session
{
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public Ending Ending { get; set; }
    /// <summary>The part of the sim that failed, when Windows noted it.</summary>
    public string? Fault { get; set; }
    public string? Preset { get; set; }
    public string? Aircraft { get; set; }
    public double Miles { get; set; }
    /// <summary>Average frames a second while flying, and what it seldom fell below.</summary>
    public double? Fps { get; set; }
    public double? Steady { get; set; }
    /// <summary>The graphics settings in use, so flights can be compared fairly.</summary>
    public string? Graphics { get; set; }
    /// <summary>Folder names and versions of the mods that were on. Only kept for recent runs.</summary>
    public Dictionary<string, string>? Mods { get; set; }

    [JsonIgnore] public TimeSpan Length => (End ?? Start) - Start;
}

public sealed record ModChange(string Id, string What);

/// <summary>Keeps the last runs of the sim, to show them and to find what changed before a crash.</summary>
public sealed class Logbook(Env env)
{
    private const int Kept = 200;
    private const int WithMods = 12;
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private string FilePath => Path.Combine(env.Data, "flights.json");

    /// <summary>Newest first.</summary>
    public List<Session> Sessions { get; private set; } = [];

    public void Load()
    {
        try
        {
            if (File.Exists(FilePath)) Sessions = JsonSerializer.Deserialize<List<Session>>(File.ReadAllText(FilePath), Json) ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Sessions = []; // Only a history. Not worth stopping for.
        }
    }

    public Session Begin(DateTime at, string? preset, string? graphics, Dictionary<string, string> mods)
    {
        var session = new Session { Start = at, Preset = preset, Graphics = graphics, Mods = mods };
        Sessions.Insert(0, session);
        Save();
        return session;
    }

    public void Save()
    {
        if (Sessions.Count > Kept) Sessions.RemoveRange(Kept, Sessions.Count - Kept);
        // The last good flight keeps its mods however long ago it was, because crashes are compared with it.
        var good = Sessions.FirstOrDefault(s => s.Ending == Ending.Fine && s.Mods is not null);
        foreach (var old in Sessions.Skip(WithMods).Where(s => s != good)) old.Mods = null;
        Directory.CreateDirectory(env.Data);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(Sessions, Json));
        File.Move(FilePath + ".tmp", FilePath, overwrite: true);
    }

    /// <summary>Mods that are new, updated or newly turned on since the last flight that ended well. Null when there was none.</summary>
    public List<ModChange>? ChangedSinceGood(Session crash)
    {
        if (crash.Mods is null) return null;
        var good = Sessions.SkipWhile(s => s != crash).Skip(1).FirstOrDefault(s => s.Ending == Ending.Fine && s.Mods is not null);
        if (good is null) return null;
        return [.. crash.Mods.Where(m => !good.Mods!.TryGetValue(m.Key, out var version) || version != m.Value)
            .Select(m => new ModChange(m.Key, good.Mods!.TryGetValue(m.Key, out var version) ? $"Updated from {version} to {m.Value}" : "Turned on since your last good flight"))
            .OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase)];
    }
}

public sealed record Crash(DateTime At, string Module, bool Hung);

/// <summary>Reads what Windows itself wrote down about programs that stopped working.</summary>
public static class Crashes
{
    public const string SimProgram = "FlightSimulator2024.exe";

    public static List<Crash> Find(string program, DateTime since)
    {
        var found = new List<Crash>();
        var query = $"*[System[Provider[@Name='Application Error' or @Name='Application Hang'] and (EventID=1000 or EventID=1002) and TimeCreated[@SystemTime>='{since.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}']]]";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, query) { ReverseDirection = true });
            while (found.Count < 50 && reader.ReadEvent() is { } entry)
            {
                using (entry)
                    if (Read(entry.ToXml(), program) is { } crash) found.Add(crash);
            }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException)
        {
            // The log is turned off or being repaired. Then Feather simply can't tell.
        }
        return found;
    }

    /// <summary>One entry of Windows' log, or null when it's about another program.</summary>
    public static Crash? Read(string xml, string program)
    {
        var root = XElement.Parse(xml);
        var ns = root.Name.Namespace;
        var system = root.Element(ns + "System");
        var data = root.Element(ns + "EventData")?.Elements(ns + "Data").ToList() ?? [];
        // Newer versions of Windows name the fields. Older ones only keep their order.
        string Field(string name, int at) => (data.FirstOrDefault(d => (string?)d.Attribute("Name") == name) ?? data.ElementAtOrDefault(at))?.Value ?? "";
        if (!Field("AppName", 0).Equals(program, StringComparison.OrdinalIgnoreCase)) return null;
        var at = (DateTime?)system?.Element(ns + "TimeCreated")?.Attribute("SystemTime") ?? DateTime.UtcNow;
        var hung = (string?)system?.Element(ns + "EventID") == "1002";
        return new Crash(at.ToUniversalTime(), hung ? "" : Field("ModuleName", 3), hung);
    }
}

/// <summary>
/// Finds the mod behind a crash by halving. The person flies with half of the suspects on,
/// says whether it crashed, and the other half is ruled out.
/// </summary>
public sealed class Hunt
{
    /// <summary>What was on before, to put back at the end.</summary>
    public List<string> Before { get; set; } = [];
    public List<string> Suspects { get; set; } = [];
    /// <summary>The suspects that are on in this try.</summary>
    public List<string> Trying { get; set; } = [];
    public List<string> Cleared { get; set; } = [];
    public int Tries { get; set; } = 1;
    /// <summary>At least one try went well, so the crash does depend on a mod.</summary>
    public bool WentWell { get; set; }
    public bool IsDone { get; set; }

    /// <summary>The likely cause. Null while looking, and when it turned out not to be a mod.</summary>
    [JsonIgnore] public string? Cause => IsDone && Suspects.Count == 1 ? Suspects[0] : null;
    [JsonIgnore] public IReadOnlyList<string> On => [.. Cleared, .. Trying];
    /// <summary>About how many more starts it takes, this one included.</summary>
    [JsonIgnore] public int Left => IsDone ? 0 : Suspects.Count <= 1 ? 1 : (int)Math.Ceiling(Math.Log2(Suspects.Count)) + (WentWell ? 0 : 1);

    /// <summary>Starts with what changed since the last good flight, because that's the likeliest cause.</summary>
    public static Hunt Begin(IReadOnlyList<string> on, IReadOnlyCollection<string> changed)
    {
        var suspects = on.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var fresh = suspects.Where(s => changed.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        var hunt = new Hunt { Before = [.. suspects], Suspects = suspects };
        if (suspects.Count == 0) hunt.IsDone = true;
        else hunt.Trying = fresh.Count > 0 && fresh.Count < suspects.Count ? [.. suspects.Except(fresh)] : hunt.Half();
        return hunt;
    }

    private List<string> Half() => [.. Suspects.Take(Suspects.Count / 2)];

    public void Answer(bool crashed)
    {
        if (IsDone) return;
        if (crashed)
        {
            if (Trying.Count == 0)
            {
                // It crashed with every suspect off, so none of them is to blame.
                Suspects = [];
                IsDone = true;
                return;
            }
            Suspects = [.. Trying];
        }
        else
        {
            WentWell = true;
            Cleared.AddRange(Trying);
            Suspects = [.. Suspects.Except(Trying, StringComparer.OrdinalIgnoreCase)];
        }
        Tries++;
        if (Suspects.Count <= 1 && WentWell)
        {
            Trying = [];
            IsDone = true;
            return;
        }
        // When every try crashed, the last one flies without the suspect. If that crashes too, it isn't a mod.
        Trying = Suspects.Count <= 1 ? [] : Half();
    }
}
