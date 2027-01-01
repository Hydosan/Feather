using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Feather.Core;

public sealed record Stop(string Code, string Name, string Runway);

/// <summary>The person's own flight plan from SimBrief.</summary>
public sealed record FlightPlan(string Number, string Aircraft, Stop From, Stop To, string Alternate, int Cruise, int Miles, TimeSpan Air, DateTime? Departs, string Route, DateTime Made)
{
    private static string FileFor(Env env) => Path.Combine(env.Data, "plan.json");

    public static FlightPlan? Load(Env env)
    {
        try { return File.Exists(FileFor(env)) ? JsonSerializer.Deserialize<FlightPlan>(File.ReadAllText(FileFor(env))) : null; }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    public void Save(Env env)
    {
        Directory.CreateDirectory(env.Data);
        File.WriteAllText(FileFor(env), JsonSerializer.Serialize(this));
    }

    public static void Forget(Env env) => File.Delete(FileFor(env));

    /// <summary>
    /// Fetches the newest plan. SimBrief asks apps to do this only when the person presses a button, never by themselves.
    /// </summary>
    public static async Task<FlightPlan> Fetch(string name, CancellationToken cancel = default)
    {
        name = name.Trim();
        var who = name.Length is > 0 and <= 7 && name.All(char.IsAsciiDigit) ? "userid" : "username";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        using var answer = await GitHub.Http.GetAsync($"https://www.simbrief.com/api/xml.fetcher.php?{who}={Uri.EscapeDataString(name)}&json=v2&client=feather", limit.Token);
        if (answer.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            throw new InvalidDataException($"SimBrief has no flight plan for {name}. Check the name, or make a plan there first.");
        if (!answer.IsSuccessStatusCode) throw new IOException("SimBrief isn't answering. Try again in a few minutes.");
        try
        {
            return Read(await answer.Content.ReadAsStringAsync(limit.Token));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("SimBrief sent a plan Feather can't read.");
        }
    }

    public static FlightPlan Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        string Get(string part, string name) => doc.RootElement.TryGetProperty(part, out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString()!.Trim(), JsonValueKind.Number => v.GetRawText(), _ => "" } : "";
        int Number(string part, string name) => double.TryParse(Get(part, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? (int)n : 0;
        DateTime? Time(string part, string name) => long.TryParse(Get(part, name), out var n) && n > 0 ? DateTimeOffset.FromUnixTimeSeconds(n).UtcDateTime : null;
        Stop Place(string part) => new(Get(part, "icao_code").ToUpperInvariant(), CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Get(part, "name").ToLowerInvariant()), Get(part, "plan_rwy"));

        var (from, to) = (Place("origin"), Place("destination"));
        if (from.Code.Length == 0 || to.Code.Length == 0) throw new InvalidDataException("That SimBrief plan has no airports in it.");
        return new FlightPlan(
            Get("general", "icao_airline") + Get("general", "flight_number"),
            Get("aircraft", "name") is { Length: > 0 } name ? name : Get("aircraft", "icaocode"),
            from, to, Place("alternate").Code, Number("general", "initial_altitude"), Number("general", "route_distance"),
            TimeSpan.FromSeconds(Number("times", "est_time_enroute")), Time("times", "sched_out"), Get("general", "route"), Time("params", "time_generated") ?? DateTime.UtcNow);
    }
}

/// <summary>The latest report from an airport's weather station.</summary>
public sealed record Weather(string Station, string Kind, string Wind, string Sight, string Sky, int? Celsius, string Raw, DateTime At)
{
    /// <summary>Real weather from the US National Weather Service, which covers airports worldwide.</summary>
    public static async Task<Dictionary<string, Weather>> Fetch(IEnumerable<string> airports, CancellationToken cancel = default)
    {
        var ids = airports.Where(a => a.Length == 4 && a.All(char.IsAsciiLetterOrDigit)).Distinct().ToList();
        if (ids.Count == 0) return [];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var answer = await GitHub.Http.GetAsync($"https://aviationweather.gov/api/data/metar?ids={string.Join(',', ids)}&format=json", limit.Token);
        answer.EnsureSuccessStatusCode();
        return answer.StatusCode == HttpStatusCode.NoContent ? [] : Read(await answer.Content.ReadAsStringAsync(limit.Token));
    }

    public static Dictionary<string, Weather> Read(string json)
    {
        var found = new Dictionary<string, Weather>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        foreach (var report in doc.RootElement.EnumerateArray())
        {
            string Text(string name) => report.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString()!, JsonValueKind.Number => v.GetRawText(), _ => "" } : "";
            double? Number(string name) => double.TryParse(Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
            var (speed, gust) = (Number("wspd"), Number("wgst"));
            var wind = speed switch
            {
                null => "",
                0 => "Calm",
                _ => (Number("wdir") is { } from ? $"{from:000}\u00B0" : "Variable") + $" at {speed:0} kt" + (gust > speed ? $", gusts {gust:0}" : ""),
            };
            var layers = report.TryGetProperty("clouds", out var clouds) && clouds.ValueKind == JsonValueKind.Array
                ? clouds.EnumerateArray().Select(c => (Cover: c.TryGetProperty("cover", out var k) ? k.GetString() ?? "" : "", Base: c.TryGetProperty("base", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt32() : (int?)null)).ToList() : [];
            // What matters to a pilot is the lowest layer that covers most of the sky.
            var ceiling = layers.Where(l => l.Cover is "BKN" or "OVC" or "OVX").Select(l => l.Base).Min();
            var lowest = layers.Select(l => l.Base).Min();
            var sky = ceiling is { } feet ? $"Ceiling {feet:N0} ft" : lowest is { } few ? $"Some cloud at {few:N0} ft" : "No low cloud";
            var station = Text("icaoId");
            if (station.Length == 0 || found.ContainsKey(station)) continue;
            found[station] = new Weather(station, Text("fltCat"), wind, Text("visib") is { Length: > 0 } sight ? $"{sight} mi" : "", sky,
                Number("temp") is { } t ? (int)Math.Round(t, MidpointRounding.AwayFromZero) : null, Text("rawOb"),
                DateTimeOffset.FromUnixTimeSeconds((long)(Number("obsTime") ?? 0)).UtcDateTime);
        }
        return found;
    }
}
