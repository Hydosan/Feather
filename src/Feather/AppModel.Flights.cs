using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using Feather.Controls;
using Feather.Core;

namespace Feather;

/// <summary>Presets that carry a whole setup, starting the sim, and what happened in each flight.</summary>
public sealed partial class AppModel
{
    private Logbook _log;
    private Session? _session;
    private CancellationTokenSource? _ends;

    // --- Presets ---

    private string About(Preset preset, int mods)
    {
        var parts = new List<string> { Count(mods, "mod", "mods") };
        if (preset.Graphics != PresetGraphics.Keep) parts.Add(preset.Graphics == PresetGraphics.Saved ? "own graphics" : $"{preset.Graphics.ToString().ToLowerInvariant()} graphics");
        if (preset.Tools.Count > 0) parts.Add(Count(preset.Tools.Count, "tool", "tools"));
        return string.Join(", ", parts);
    }

    /// <summary>Makes a preset, or changes one.</summary>
    public async Task EditPreset(Preset? preset)
    {
        var installed = await Task.Run(_tools.Installed);
        var tools = Tools.Catalog.Select(t => t.Id).Concat(_state.Tools.Keys).Concat(StudioRows.Select(s => s.Id)).Distinct()
            .Where(id => File.Exists(ProgramOf(id, installed))).Select(id => new ToolPick(id, NameOf(id), preset?.Tools.Contains(id) == true)).ToList();
        var on = OnNow();
        var sheet = new PresetSheet(preset, on.Count, preset is not null && on.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(preset.Addons), tools, HasSim);
        if (!await Ask(sheet))
        {
            if (sheet.Wants == PresetWish.Delete && preset is not null) await DeletePreset(preset);
            if (sheet.Wants == PresetWish.Shortcut && preset is not null) await MakeShortcut(preset);
            return;
        }
        var name = sheet.Name.Trim();
        if (name.Length == 0) name = "My preset";
        // Saving under a name that exists replaces that one, as people expect from files.
        preset ??= _state.Presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        var made = preset is null;
        if (made) _state.Presets.Add(preset = new Preset());
        preset!.Name = name;
        if (made || sheet.TakesMods) preset.Addons = OnNow();
        preset.Graphics = sheet.Graphics;
        if (sheet.Graphics == PresetGraphics.Saved && (preset.Settings.Count == 0 || sheet.TakesGraphics)) await Try(() => { preset.Settings = _tuner?.Current() ?? []; return Task.CompletedTask; });
        if (sheet.Graphics != PresetGraphics.Saved) preset.Settings = [];
        preset.Tools = [.. sheet.Tools.Where(t => t.Chosen).Select(t => t.Id)];
        if (made || sheet.TakesMods) _state.ActivePreset = preset.Id;
        if (preset.Id == _state.ActivePreset) AimFor(preset);
        _state.Save(_env);
        ReloadPresets();
        Say(made ? $"Saved {name}." : $"Changed {name}.");
    }

    private List<string> OnNow() => [.. Addons.Where(a => a.IsOn && !a.IsBroken).Select(a => a.Addon.Id).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Makes the Graphics page aim for what the preset asks.</summary>
    private void AimFor(Preset preset)
    {
        if (preset.Graphics == PresetGraphics.Keep) return;
        if (preset.Graphics == PresetGraphics.Saved) _state.KeepOwnSettings = true;
        else
        {
            var goal = (Goal)(preset.Graphics - PresetGraphics.Smoother);
            if (goal != _state.Goal) _state.OwnChoices.Clear();
            (_state.Goal, _state.KeepOwnSettings) = (goal, false);
        }
        LoadTuning();
        Raise(nameof(GoalIndex));
        Raise(nameof(KeepOwnSettings));
    }

    /// <summary>Writes the preset's graphics for the next start.</summary>
    private async Task UseGraphics(Preset preset)
    {
        if (_tuner is null) return;
        if (preset.Graphics == PresetGraphics.Saved)
        {
            var values = await Locked(() => _tuner.Differing(preset.Settings));
            if (values.Count > 0) await Locked(() => _tuner.Apply(values));
            LoadTuning();
        }
        else if (preset.Graphics != PresetGraphics.Keep && ChangeCount > 0) await ApplyTuning();
    }

    // --- Starting ---

    public bool QuickStart
    {
        get => _state.QuickStart;
        set
        {
            _state.QuickStart = value;
            _state.Save(_env);
            Raise();
        }
    }

    /// <summary>How often the sim was started, for the window check.</summary>
    internal int Launches { get; private set; }

    /// <summary>Sets up everything a preset holds, then starts the sim.</summary>
    public Task Fly(Preset? preset = null) => Try(async () =>
    {
        if (_install is null) throw new InvalidOperationException("Flight Simulator 2024 isn't on this PC yet.");
        if (SimRunning) throw new InvalidOperationException("The sim is already running. Close it first, because it only reads mods and graphics when it starts.");
        if (preset is not null && preset.Id != _state.ActivePreset) await Apply(preset, quiet: true);
        if (ActivePreset is { } now) await UseGraphics(now);
        Depart(ActivePreset?.Name ?? "Your mods", $"{Count(OnNow().Count, "mod", "mods")} on", ActivePreset is { Graphics: not PresetGraphics.Keep and var aim } ? aim == PresetGraphics.Saved ? "This preset's own graphics" : $"{aim} graphics" : "Graphics as you left them", QuickStart ? "Without the intro" : null,
            ActivePreset is { Tools.Count: > 0 and var tools } ? $"{Count(tools, "tool opens", "tools open")} with it" : null);
        Launches++;
        if (!_env.IsTest) Sim.Launch(_install, QuickStart);
    });

    /// <summary>What's shown while the sim starts.</summary>
    public Departure? Leaving { get; private set => Set(ref field, value); }

    /// <summary>Fills the window with what you're flying with until the sim is there. A click or Esc brings Feather back sooner.</summary>
    private async void Depart(string name, params string?[] with)
    {
        if (!App.IsShown)
        {
            Say($"Starting Flight Simulator. {name}.");
            return;
        }
        Screen = Screen.Fly; // Other programs' windows and web pages would draw above it.
        var now = Leaving = new Departure(name, [.. with.OfType<string>()]);
        var until = DateTime.UtcNow.AddSeconds(_env.IsTest ? 1.4 : 40);
        while (!SimRunning && DateTime.UtcNow < until && !now.Done.Task.IsCompleted) await Task.WhenAny(now.Done.Task, Task.Delay(200));
        if (SimRunning && !now.Done.Task.IsCompleted)
        {
            now.IsOpen = true;
            await Task.WhenAny(now.Done.Task, Task.Delay(1600));
        }
        if (Leaving == now) Leaving = null;
    }

    public Preset? PresetNamed(string idOrName) => _state.Presets.FirstOrDefault(p => p.Id == idOrName) ?? _state.Presets.FirstOrDefault(p => p.Name.Equals(idOrName, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>One flight with every mod off. They come back by themselves afterwards.</summary>
    public Task FlyWithoutMods() => Try(async () =>
    {
        if (SimRunning) throw new InvalidOperationException("The sim is already running. Close it first.");
        _state.Parked = OnNow();
        _state.Save(_env);
        await OnlyOn([]);
        Depart("Without mods", $"{Count(_state.Parked.Count, "mod comes", "mods come")} back on when the sim closes", QuickStart ? "Without the intro" : null);
        Launches++;
        if (!_env.IsTest) Sim.Launch(_install!, QuickStart);
    });

    private async Task Unpark()
    {
        if (_state.Parked is not { } parked) return;
        await OnlyOn(parked);
        _state.Parked = null;
        _state.Save(_env);
        Say($"Turned your {Count(parked.Count, "mod", "mods")} back on.");
    }

    /// <summary>Turns exactly these mods on and the rest off.</summary>
    private async Task OnlyOn(IReadOnlyCollection<string> ids)
    {
        await Locked(() => _library!.Apply(new Preset { Addons = [.. ids] }, _library.Scan()));
        await Rescan();
    }

    public Task MakeShortcut(Preset preset) => Try(async () =>
    {
        var desktop = _env.IsTest ? _env.Home : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var name = string.Concat(preset.Name.Split(Path.GetInvalidFileNameChars())).Trim();
        var link = Path.Combine(desktop, $"Fly {(name.Length > 0 ? name : "preset")}.lnk");
        await Task.Run(() => Studios.MakeShortcut(link, Environment.ProcessPath!, $"--fly {preset.Id}", $"Starts Flight Simulator with {preset.Name}", Environment.ProcessPath!));
        Say($"Put \u201C{Path.GetFileNameWithoutExtension(link)}\u201D on your desktop.");
    });

    // --- Each run of the sim ---

    public ObservableCollection<FlightRow> Flights { get; } = [];
    public LiveRow Live { get; } = new();
    public bool IsIdle => !SimRunning;

    /// <summary>Replaced by the window check, which has no crashes to look up.</summary>
    internal Func<DateTime, List<Crash>> FindCrashes { get; set; } = since => Crashes.Find(Crashes.SimProgram, since);

    private Dictionary<string, string> Snapshot() => Addons.Where(a => a.IsOn && !a.IsBroken).DistinctBy(a => a.Addon.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(a => a.Addon.Id, a => a.Addon.Version, StringComparer.OrdinalIgnoreCase);

    private string? GraphicsNow()
    {
        try { return _tuner is null ? null : string.Join(';', _tuner.Current().OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key}={s.Value}")); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Notices flights that ended while Feather was closed.</summary>
    private async Task CatchUp()
    {
        _session = null;
        if (_install is null || _env.IsTest && !_log.Sessions.Any()) { ShowFlights(); return; }
        if (!_env.IsTest && Sim.IsRunning()) { ShowFlights(); return; } // Still the same flight.
        var last = _log.Sessions.FirstOrDefault();
        var since = last is null ? DateTime.UtcNow.AddDays(-3) : last.End ?? last.Start;
        var crash = (await Task.Run(() => FindCrashes(since))).FirstOrDefault(c => c.At > since.AddSeconds(5));
        if (last is { End: null })
        {
            // When it ended is anyone's guess, unless Windows wrote down a crash.
            (last.End, last.Ending, last.Fault) = crash is null ? (last.Start, Ending.Unknown, null) : (crash.At, Ending.Crashed, crash.Module);
            _log.Save();
        }
        else if (crash is not null)
        {
            var missed = _log.Begin(crash.At, ActivePreset?.Name, GraphicsNow(), Snapshot());
            (missed.End, missed.Ending, missed.Fault) = (crash.At, Ending.Crashed, crash.Module);
            _log.Save();
        }
        ShowFlights();
        await Unpark();
    }

    private void SimStarted()
    {
        if (_session is not null) return;
        _session = _log.Sessions.FirstOrDefault() is { End: null } open ? open : _log.Begin(DateTime.UtcNow, ActivePreset?.Name, GraphicsNow(), Snapshot());
        _ends = new CancellationTokenSource();
        Live.Begin(_session.Start);
        if (_state.WatchesFrames) _ = Listen(Pipe, _ends.Token);
        ShowNotice();
    }

    internal string Pipe { get; set; } = SimLink.SimPipe;
    private SimLink? _link;

    private async Task Listen(string pipe, CancellationToken cancel)
    {
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => { if (_link is not null) Live.Show(_link); };
        tick.Start();
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                _link = new SimLink();
                var link = _link;
                await Task.Run(() => link.Listen(pipe, cancel), CancellationToken.None);
                if (_session is { } session) Keep(link, session);
                // The link opens some time after the sim does.
                await Task.Delay(5000, cancel);
            }
        }
        catch (OperationCanceledException) { /* The sim ended. */ }
        finally
        {
            tick.Stop();
            _link = null;
        }
    }

    private static void Keep(SimLink link, Session session)
    {
        session.Aircraft = link.Aircraft ?? session.Aircraft;
        session.Miles += link.Miles;
        if (link.Meter.Result is { } frames) (session.Fps, session.Steady) = frames;
    }

    private async Task SimEnded()
    {
        if (_session is not { } session) return;
        _session = null;
        var ended = DateTime.UtcNow;
        if (_link is { } link) Keep(link, session);
        _ends?.Cancel();
        // Windows takes a moment to write down a crash.
        await Task.Delay(_env.IsTest ? 50 : 5000);
        var crash = (await Task.Run(() => FindCrashes(session.Start))).FirstOrDefault();
        session.End = ended;
        session.Fault = crash?.Module;
        session.Ending = crash is not null ? Ending.Crashed : session.Length > TimeSpan.FromMinutes(3) ? Ending.Fine : Ending.Unknown;
        await Try(() => { _log.Save(); return Task.CompletedTask; });
        ShowFlights();
        await Try(Unpark);
        if (_state.Hunt is not null && crash is not null) await TryNext(crashed: true);
        _ = LoadShots();
    }

    private void ShowFlights()
    {
        Flights.Clear();
        foreach (var session in _log.Sessions.Where(s => s.End is not null).Take(5)) Flights.Add(new FlightRow(session));
        Raise(nameof(HasFlights));
        Raise(nameof(FramesText));
        ShowNotice();
    }

    public bool HasFlights => Flights.Count > 0;

    // --- Frame rates before and after a change ---

    public bool WatchesFrames
    {
        get => _state.WatchesFrames;
        set
        {
            _state.WatchesFrames = value;
            _state.Save(_env);
            Raise();
            Raise(nameof(FramesText));
        }
    }

    /// <summary>Compares flights with these graphics settings against the ones before the last change.</summary>
    public string FramesText
    {
        get
        {
            var measured = _log.Sessions.Where(s => s.Fps is not null).ToList();
            if (measured.Count == 0) return !_state.WatchesFrames ? "Turned off in Settings." : "Fly for a minute and your frame rate shows up here. Feather counts frames only while you're flying.";
            var now = GraphicsNow();
            var after = measured.Where(s => s.Graphics == now).Take(5).ToList();
            var older = measured.FirstOrDefault(s => s.Graphics != now);
            var before = measured.Where(s => older is not null && s.Graphics == older.Graphics).Take(5).ToList();
            static string Rate(List<Session> all) => $"{all.Average(s => s.Fps!.Value):0} frames a second, seldom below {all.Average(s => s.Steady!.Value):0}";
            if (after.Count == 0) return $"Before your last change: {Rate(before)}. Fly once more to see what it did.";
            return before.Count == 0 ? $"{Rate(after)}. Change something and Feather compares the next flight with this." : $"Now {Rate(after)}. Before your last change it was {Rate(before)}.";
        }
    }

    /// <summary>Measures a short stretch while flying.</summary>
    public Task Measure() => Try(async () =>
    {
        if (_link is not { IsLinked: true } link) throw new InvalidOperationException("Feather isn't connected to the sim yet. Load into a flight, then try again.");
        var job = Begin("Measuring for 30 seconds. Keep flying as you would.");
        var meter = link.Measure();
        var tries = 0;
        while (meter.Seconds < 30 && link.IsLinked && tries++ < 400)
        {
            await Task.Delay(250);
            job.Progress = meter.Seconds / 30.0;
        }
        if (meter.Result is var (average, steady)) Finish(job, $"{average:0} frames a second on average, and seldom below {steady:0}.");
        else Fail(job, "That was too short to measure. Stay in the cockpit with the sim unpaused.");
    });

    // --- After a crash ---

    public NoticeRow? Notice { get; private set => Set(ref field, value); }

    private void ShowNotice()
    {
        Raise(nameof(HeroText));
        if (_state.Hunt is { } hunt)
        {
            var tried = Count(hunt.On.Count, "mod is", "mods are");
            Notice = new NoticeRow("Looking for the mod behind your crashes",
                SimRunning ? "Fly until it would normally crash. If it does, Feather notices by itself." : $"Start {hunt.Tries}, and about {hunt.Left} to go. {tried} on for this one. Start the sim and fly until it would normally crash.",
                new("It crashed", () => TryNext(true)), new("It went fine", () => TryNext(false)), new("Stop looking", StopHunt));
            return;
        }
        var crash = _log.Sessions.FirstOrDefault(s => s.End is not null);
        Notice = SimRunning || crash is not { Ending: Ending.Crashed } || _state.SeenCrash == crash.Start ? null
            : new NoticeRow($"The sim crashed {FlightRow.Day(crash.End!.Value)} at {crash.End.Value.ToLocalTime():HH:mm}", Blame(crash),
                new("Find the cause", () => ShowCrash(crash)), null, new("Dismiss", () => { _state.SeenCrash = crash.Start; _state.Save(_env); ShowNotice(); return Task.CompletedTask; }));
    }

    private string Blame(Session crash)
    {
        var changed = _log.ChangedSinceGood(crash)?.Count ?? 0;
        var driver = crash.Fault?.ToLowerInvariant() switch
        {
            { } f when f.StartsWith("nvwgf") || f.StartsWith("nvd3d") || f.StartsWith("nvoglv") => "Windows blames the NVIDIA driver, so a driver update may help too. ",
            { } f when f.StartsWith("amdxx") || f.StartsWith("atidx") => "Windows blames the AMD driver, so a driver update may help too. ",
            _ => "",
        };
        return driver + (changed > 0 ? $"{Count(changed, "mod has", "mods have")} changed since your last good flight." : "Feather can work out whether one of your mods did it.");
    }

    public async Task ShowCrash(Session crash)
    {
        var changed = _log.ChangedSinceGood(crash) ?? [];
        var rows = changed.Select(c => (Change: c, Row: Addons.FirstOrDefault(a => a.Addon.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase)))).Where(c => c.Row is not null).Select(c => new ChangeRow(c.Row!, c.Change.What)).ToList();
        var on = OnNow();
        var tries = on.Count == 0 ? 0 : Hunt.Begin(on, [.. rows.Select(r => r.Row.Addon.Id)]).Left;
        var sheet = new CrashSheet(crash, rows, on.Count, tries);
        if (!await Ask(sheet) || on.Count == 0) return;
        await Try(async () =>
        {
            _state.Hunt = Hunt.Begin(on, [.. rows.Where(r => r.Row.IsOn).Select(r => r.Row.Addon.Id)]);
            _state.SeenCrash = crash.Start;
            _state.Save(_env);
            await OnlyOn(_state.Hunt.On.ToList());
            ShowNotice();
        });
    }

    private Task TryNext(bool crashed) => Try(async () =>
    {
        if (_state.Hunt is not { } hunt) return;
        if (SimRunning) throw new InvalidOperationException("Close the sim first, because mods only change when it starts.");
        hunt.Answer(crashed);
        if (hunt.IsDone)
        {
            await EndHunt(hunt);
            return;
        }
        _state.Save(_env);
        await OnlyOn(hunt.On.ToList());
        ShowNotice();
    });

    private async Task EndHunt(Hunt hunt)
    {
        var cause = hunt.Cause;
        await OnlyOn([.. hunt.Before.Where(id => id != cause)]);
        _state.Hunt = null;
        if (cause is not null) _state.ActivePreset = null;
        _state.Save(_env);
        Raise(nameof(ActivePreset));
        ShowNotice();
        var row = Addons.FirstOrDefault(a => a.Addon.Id.Equals(cause, StringComparison.OrdinalIgnoreCase));
        if (cause is null) await Ask(new ConfirmSheet("It isn't one of your mods", "The sim crashed with every suspect off. All your mods are back on. A graphics driver update, or verifying the sim's files in Steam or the Xbox app, is the next thing to try.", "OK", "Close"));
        else if (await Ask(new ConfirmSheet($"Most likely it's {row?.Title ?? cause}", "Feather turned it off and put everything else back on. Look for a newer version on its page, or leave it off.", "Show it", "Close")) && row is not null)
        {
            Kind = Kinds[0];
            (Filter, Search) = (Filters[0], "");
            Screen = Screen.Library;
            Selected = row;
        }
    }

    private Task StopHunt() => Try(async () =>
    {
        if (_state.Hunt is not { } hunt) return;
        await OnlyOn(hunt.Before);
        _state.Hunt = null;
        _state.Save(_env);
        ShowNotice();
        Say("Stopped looking. All your mods are back the way they were.");
    });
}

/// <summary>The moment between pressing Fly and the sim being there.</summary>
public sealed class Departure(string name, IReadOnlyList<string> with) : Observable
{
    public string Name => name;
    public IReadOnlyList<string> With => with;
    public bool IsOpen { get; set { if (Set(ref field, value)) Raise(nameof(Status)); } }
    public string Status => IsOpen ? "Flight Simulator is open. Have a good flight." : "Starting Flight Simulator";
    public TaskCompletionSource Done { get; } = new();
}
