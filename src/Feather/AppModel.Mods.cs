using System.Collections.ObjectModel;
using System.IO;
using Feather.Core;

namespace Feather;

/// <summary>Changing several mods at once, taking changes back, and what belongs together.</summary>
public sealed partial class AppModel
{
    // --- Going back ---

    private readonly Stack<(string Said, Func<Task> Back)> _undo = new();

    private void CanGoBack(string said, Func<Task> back) => _undo.Push((said, back));
    public bool HasUndo => _undo.Count > 0;

    /// <summary>Takes back the last change to your mods.</summary>
    public Task GoBack() => Try(async () =>
    {
        if (!_undo.TryPop(out var last)) return;
        await last.Back();
        _state.Save(_env);
        await Rescan();
        Raise(nameof(ActivePreset));
        Say(last.Said);
    });

    // --- Several at once ---

    /// <summary>The mods picked in the library, when that's more than one.</summary>
    public IReadOnlyList<AddonRow> Chosen { get; private set { if (Set(ref field, value)) { Raise(nameof(IsChoosing)); Raise(nameof(ChosenTitle)); Raise(nameof(ChosenSize)); } } } = [];
    public bool IsChoosing => Chosen.Count > 1;
    public string ChosenTitle => $"{Chosen.Count} mods chosen";
    public string ChosenSize => $"{Files.Size(Chosen.Sum(r => r.Addon.Size))}, {Chosen.Count(r => r.IsOn)} on";
    public void Choose(IReadOnlyList<AddonRow> rows) => Chosen = [.. rows];

    private Task SwitchTo(IReadOnlyCollection<string> ids, bool on) => Locked(() =>
    {
        foreach (var addon in _library!.Scan().Where(a => a.Enabled != on && ids.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).ToList()) _library.SetEnabled(addon, on);
    });

    public Task SwitchChosen(bool on) => Try(async () =>
    {
        var ids = Chosen.Where(r => r.IsOn != on && r.CanSwitch).Select(r => r.Addon.Id).ToList();
        if (ids.Count == 0) return;
        await SwitchTo(ids, on);
        _state.ActivePreset = null;
        _state.Save(_env);
        CanGoBack($"Turned {Count(ids.Count, "mod", "mods")} {(on ? "off" : "on")} again.", () => SwitchTo(ids, !on));
        await Rescan();
        Raise(nameof(ActivePreset));
        Raise(nameof(ChosenSize));
        Say($"Turned {Count(ids.Count, "mod", "mods")} {(on ? "on" : "off")}.", "Undo", () => _ = GoBack());
        NoteRunning();
    });

    /// <summary>Takes mods out. They can come back until Feather closes, and after that from the Recycle Bin.</summary>
    public Task Remove(IReadOnlyList<AddonRow> rows) => Try(async () =>
    {
        if (rows.Count == 0) return;
        var (name, elsewhere) = (rows.Count == 1 ? rows[0].Title : $"{rows.Count} mods", rows.All(r => r.Addon.Place == Place.Elsewhere));
        var aside = await Locked(() => _library!.SetAside(rows.Select(r => r.Addon)));
        _state.Save(_env);
        if (rows.Contains(Selected)) Selected = null;
        Chosen = [];
        await Rescan();
        if (aside.Count > 0) CanGoBack($"{name} {(rows.Count == 1 ? "is" : "are")} back.", () => Locked(() => _library!.PutBack(aside)));
        var where = elsewhere ? "The files stay where they are." : "The files go to the Recycle Bin when Feather closes.";
        if (aside.Count == rows.Count) Say($"Removed {name}. {where}", "Undo", () => _ = GoBack());
        else Say($"Removed {name}. {(rows.Count == 1 ? "It's" : "Those on another drive are")} in the Recycle Bin.");
    });

    public Task RemoveChosen() => Remove(Chosen);

    public void AddChosenTo(Preset preset)
    {
        var added = Chosen.Select(r => r.Addon.Id).Except(preset.Addons, StringComparer.OrdinalIgnoreCase).ToList();
        preset.Addons.AddRange(added);
        if (preset.Id == _state.ActivePreset && Chosen.Any(r => !r.IsOn)) _state.ActivePreset = null;
        _state.Save(_env);
        ReloadPresets();
        Say(added.Count == 0 ? $"They were already in {preset.Name}." : $"Added {Count(added.Count, "mod", "mods")} to {preset.Name}.");
    }

    /// <summary>Files the chosen mods under another category, in its folder too.</summary>
    public Task MoveChosen(AddonKind kind) => Try(async () =>
    {
        var rows = Chosen.ToList();
        foreach (var row in rows) Remember(row.Addon.Id, c => c.Kind = kind == row.Addon.OwnKind ? null : kind);
        _state.Save(_env);
        await Rescan();
        if (_state.SortsMods)
        {
            var ids = rows.Select(r => r.Addon.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            await Locked(() => _library!.Sort([.. _library.Scan().Where(a => a.Place == Place.Library && ids.Contains(a.Id))]));
            await Rescan();
        }
        Say($"Moved {Count(rows.Count, "mod", "mods")} to {Kinds[1 + (int)kind].Name}.");
    });

    // --- Newer versions ---

    public string UpdateLabel => UpdateCount == 1 ? "1 update" : $"{UpdateCount} updates";

    /// <summary>Shows what's new in each mod, then updates the ones that stay ticked.</summary>
    public async Task UpdateAll()
    {
        var sheet = new UpdateSheet([.. Addons.Where(r => r.HasUpdate).Select(r => new UpdateItem(r))]);
        if (sheet.Items.Count == 0 || !await Ask(sheet)) return;
        // One after another, so a slow connection finishes the first before starting the next.
        foreach (var item in sheet.Items.Where(i => i.Chosen)) await UpdateMod(item.Row);
    }

    public Task RollBack(AddonRow row) => Try(async () =>
    {
        var (from, to) = (row.Addon.Version, row.Previous);
        await Locked(() => _library!.RollBack(row.Addon));
        // What was just taken back shouldn't be offered again. The next release is.
        Remember(row.Addon.Id, c => (c.Refused, c.Release) = (_newest.TryGetValue(row.Addon.Id, out var newest) ? newest.Version : c.Release, null));
        _state.Save(_env);
        await Rescan();
        Describe(row);
        Say($"{row.Title} is back to {to}. Version {from} is kept, in case you want it again.");
        NoteRunning();
    });

    /// <summary>Looks up what the detail panel needs beyond the list.</summary>
    public async void Describe(AddonRow row)
    {
        if (_library is { } library) row.Previous = row.Addon.Place == Place.Library ? await Task.Run(() => library.PreviousVersion(row.Addon.Id)) : null;
    }

    // --- Liveries with their aircraft ---

    private void PutWithAircraft()
    {
        var rows = Addons.GroupBy(r => r.Addon.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var owned = Library.Wardrobe([.. Addons.Select(r => r.Addon)]).GroupBy(l => l.Value, l => rows[l.Key], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var tucked = owned.Values.SelectMany(l => l).ToHashSet();
        foreach (var row in Addons) row.Dress(tucked.Contains(row), owned.GetValueOrDefault(row.Addon.Id) ?? []);
    }

    // --- Bought in the sim ---

    private readonly FilterRow _boughtKind = new("Marketplace", _ => false);
    public ObservableCollection<AddonRow> Bought { get; } = [];
    public bool ShowsBought => Kind == _boughtKind;

    private void ShowBought(List<Addon> bought)
    {
        if (!Bought.Select(r => r.Addon.Path).SequenceEqual(bought.Select(a => a.Path)))
        {
            Bought.Clear();
            foreach (var addon in bought) Bought.Add(new AddonRow(addon, this));
        }
        if (bought.Count > 0 && !Kinds.Contains(_boughtKind)) Kinds.Add(_boughtKind);
        else if (bought.Count == 0 && Kinds.Contains(_boughtKind))
        {
            if (Kind == _boughtKind) Kind = Kinds[0];
            Kinds.Remove(_boughtKind);
        }
    }

    /// <summary>Opens a web search for something a mod needs.</summary>
    public void LookFor(string package) => OpenPage($"https://duckduckgo.com/?q={Uri.EscapeDataString($"\"{package}\" msfs 2024")}");
}
