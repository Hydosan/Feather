using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using Feather.Core;

namespace Feather;

/// <summary>The studios' own apps, found, opened and followed from here.</summary>
public sealed partial class AppModel
{
    private readonly Studios _studios;
    public IReadOnlyList<StudioRow> StudioRows { get; }
    public StudioRow? Studio { get; set { if (value is not null) Set(ref field, value); } }
    private static bool IsStudio(string id) => Studios.Catalog.Any(s => s.Id == id);

    private async Task FindStudios()
    {
        var found = await Task.Run(_studios.Find);
        foreach (var row in StudioRows) row.Program = _state.Studios.TryGetValue(row.Id, out var chosen) && File.Exists(chosen) ? chosen : found.GetValueOrDefault(row.Id);
        // The one you use most likely comes first: an app that's here, else mods from that studio.
        Studio ??= StudioRows.FirstOrDefault(s => s.IsFound) ?? StudioRows.FirstOrDefault(s => s.Mods.Count > 0) ?? StudioRows.First(s => s.Id == "flybywire");
        var own = StudioRows.First(s => s.Id == "flybywire");
        if (own.Picks.Count == 0)
        {
            own.Picks = [.. Picks.Essentials.Where(p => p.Repo == "flybywiresim/aircraft").Select(p => new PickRow(p, this))];
            foreach (var pick in own.Picks) _ = LoadPicture(pick);
        }
        foreach (var pick in own.Picks) pick.Refresh();
    }

    private void ShareWithStudios()
    {
        foreach (var studio in StudioRows)
            studio.Mods = [.. Addons.Concat(Bought).Where(r => Regex.IsMatch(r.Addon.Id, studio.Studio.Mods, RegexOptions.IgnoreCase)).OrderBy(r => r.Addon.Kind).ThenBy(r => r.Title)];
    }

    public Task UseStudioProgram(StudioRow row, string program) => Try(async () =>
    {
        _state.Studios[row.Id] = program;
        _state.Save(_env);
        await FindStudios();
    });

    /// <summary>Starts it even when it's running already, because that's how an app without a window is asked to show one.</summary>
    public Task OpenStudio(StudioRow row) => Try(() => Task.Run(() =>
    {
        using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(row.Program!) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(row.Program) });
    }));

    public ToolChoice? Follows(StudioRow row) => _state.Tools.GetValueOrDefault(row.Id);

    public void Follow(StudioRow row, Action<ToolChoice> change)
    {
        if (!_state.Tools.TryGetValue(row.Id, out var choice)) _state.Tools[row.Id] = choice = new ToolChoice();
        change(choice);
        _state.Save(_env);
    }
}
