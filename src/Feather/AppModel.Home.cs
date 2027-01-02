using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using Feather.Core;

namespace Feather;

/// <summary>What fills the home screen: the picture, the flight plan, the weather, and your own screenshots.</summary>
public sealed partial class AppModel
{
    // --- The large picture ---

    private AddonRow? _heroRow;
    private string? _heroFile;
    public ImageSource? Hero { get; private set { if (Set(ref field, value)) Raise(nameof(Ambient)); } }

    /// <summary>The picture whose colours fall over the window: the mod you're looking at, else the one on the home screen.</summary>
    public ImageSource? Ambient => !_state.TakesColours ? null : (Screen == Screen.Library ? Selected?.Picture : null) ?? Hero ?? (Addons.Count == 0 ? HomePicks.FirstOrDefault(p => IsPhoto(p.Picture))?.Picture : null);
    public string HeroTitle => ActivePreset?.Name ?? (Addons.Any(r => r.IsOn && !r.IsBroken) ? "Your mods" : "Flight Simulator 2024");
    public string HeroText => _state.Hunt is { } hunt ? $"{Count(hunt.On.Count, "mod", "mods")} on while looking for the crash" : ActivePreset is { } preset ? About(preset, preset.Addons.Count(id => Addons.Any(r => r.Addon.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
        : Addons.Count(r => r.IsOn && !r.IsBroken) is > 0 and var on ? $"{Count(on, "mod", "mods")} on" : "No mods on";

    private void ShowHero()
    {
        Raise(nameof(HeroTitle));
        Raise(nameof(HeroText));
        Raise(nameof(ActivePreset));
        // The mod's own picture first, then a picture you took yourself. Otherwise it's the plain feather.
        // With no mods at all it's one to start with, in its makers' picture, with their name on it.
        var lead = Addons.Count == 0 ? _homePicks.FirstOrDefault(p => p.Large is not null) : null;
        var file = (_heroRow is { } row ? PictureFor(row.Addon) : null) ?? Shots.FirstOrDefault()?.File ?? lead?.Own?.Picture;
        HeroCredit = file is not null && file == lead?.Own?.Picture ? $"{lead.Name} by {lead.Pick.By}" : null;
        Raise(nameof(ShowsFirstMods));
        if (file == _heroFile) return;
        _heroFile = file;
        _ = Load();

        async Task Load()
        {
            var picture = file is null ? null : await Task.Run(() => Pictures.Read(file, 1920));
            if (file == _heroFile) Hero = picture;
        }
    }

    /// <summary>What the large picture shows and who made it, when it's of a mod that isn't here.</summary>
    public string? HeroCredit { get; private set => Set(ref field, value); }
    public bool ShowsFirstMods => Addons.Count == 0 && HomePicks.Count > 0;

    public ObservableCollection<ShotRow> Shots { get; } = [];
    public bool HasShots => Shots.Count > 0;

    private async Task LoadShots()
    {
        var files = await Task.Run(() =>
        {
            try { return Sim.Screenshots(_env, _install, 6); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        });
        if (!files.SequenceEqual(Shots.Select(s => s.File)))
        {
            var read = await Task.Run(() => files.Select(f => new ShotRow(f, Pictures.Read(f, 480))).Where(s => s.Picture is not null).ToList());
            Shots.Clear();
            foreach (var shot in read) Shots.Add(shot);
            Raise(nameof(HasShots));
            ShowHero();
        }
    }

    public void OpenShot(ShotRow shot) => _ = Try(() => { Tools.Open(shot.File); return Task.CompletedTask; });

    // --- The next flight ---

    public FlightPlan? Plan { get; private set { if (Set(ref field, value)) { Raise(nameof(HasPlan)); Raise(nameof(PlanLine)); Raise(nameof(PlanRoute)); } } }
    public bool HasPlan => Plan is not null;
    public string PlanLine => Plan is not { } p ? "" : string.Join(", ", new[] { p.Number, p.Aircraft, $"{(int)p.Air.TotalHours} h {p.Air.Minutes:00}", $"{p.Miles:N0} nm", $"{p.Cruise:N0} ft" }.Where(t => t.Length > 0));
    public string PlanRoute => Plan is not { } p ? "" : p.Alternate.Length > 0 ? $"{p.Route}\nAlternate {p.Alternate}" : p.Route;
    public Weather? WeatherFrom { get; private set => Set(ref field, value); }
    public Weather? WeatherTo { get; private set => Set(ref field, value); }
    public string SimBriefName { get; set => Set(ref field, value); } = "";
    public bool GettingPlan { get; private set => Set(ref field, value); }
    private DateTime _weatherAt;

    /// <summary>SimBrief wants its plans fetched only when someone asks, so this runs from a button and never by itself.</summary>
    public async Task GetPlan()
    {
        var name = (SimBriefName.Trim() is { Length: > 0 } typed ? typed : _state.SimBriefName) ?? "";
        if (name.Length == 0 || GettingPlan) return;
        GettingPlan = true;
        await Try(async () =>
        {
            var plan = await FlightPlan.Fetch(name);
            _state.SimBriefName = name;
            _state.Save(_env);
            await Task.Run(() => plan.Save(_env));
            Plan = plan;
            _weatherAt = default;
            await GetWeather();
        });
        GettingPlan = false;
    }

    public void ForgetPlan() => _ = Try(() =>
    {
        FlightPlan.Forget(_env);
        (Plan, WeatherFrom, WeatherTo) = (null, null, null);
        return Task.CompletedTask;
    });

    private async Task GetWeather()
    {
        if (Plan is not { } plan || _weatherAt > DateTime.UtcNow.AddMinutes(-20)) return;
        _weatherAt = DateTime.UtcNow;
        try
        {
            var found = await Weather.Fetch([plan.From.Code, plan.To.Code]);
            (WeatherFrom, WeatherTo) = (found.GetValueOrDefault(plan.From.Code), found.GetValueOrDefault(plan.To.Code));
        }
        catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            _weatherAt = default; // Shown without weather, and tried again next time.
        }
    }

    /// <summary>Lets the window check show a plan without going online.</summary>
    internal void UsePlan(FlightPlan plan, Dictionary<string, Weather> weather) =>
        (Plan, WeatherFrom, WeatherTo, _weatherAt) = (plan, weather.GetValueOrDefault(plan.From.Code), weather.GetValueOrDefault(plan.To.Code), DateTime.UtcNow);

    // --- Something to start with ---

    /// <summary>A few recommended mods with their own pictures, for people who have none yet.</summary>
    public IReadOnlyList<PickRow> HomePicks => [.. _homePicks.Where(p => p.Picture is not null).OrderByDescending(p => p.Large is not null).ThenByDescending(p => IsPhoto(p.Picture)).Take(4)];
    /// <summary>Square pictures are usually logos.</summary>
    private static bool IsPhoto(ImageSource? picture) => picture is not null && picture.Width > picture.Height * 1.25;
    private List<PickRow> _homePicks = [];

    private async Task FillHome()
    {
        if (SimBriefName.Length == 0) SimBriefName = _state.SimBriefName ?? "";
        Plan ??= await Task.Run(() => FlightPlan.Load(_env));
        _ = GetWeather();
        await LoadShots();
        if (Addons.Count > 0 || _homePicks.Count > 0) return;
        // Essentials that are mods and have a real picture. These come from the projects' own pages and are kept for a week.
        var turn = DateOnly.FromDateTime(DateTime.Now).DayNumber;
        var mods = Picks.Essentials.Where(p => p.Tool is null).ToList();
        _homePicks = [.. Enumerable.Range(0, mods.Count).Select(i => new PickRow(mods[(i + turn) % mods.Count], this))];
        await Task.WhenAll(_homePicks.Select(LoadPicture));
        Raise(nameof(HomePicks));
        ShowHero();
        Raise(nameof(Ambient));
    }
}
