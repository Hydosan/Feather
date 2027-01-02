using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Feather.Core;

namespace Feather;

/// <summary>One file a project offers.</summary>
public sealed class OfferRow(Offer offer)
{
    public Offer Offer => offer;
    public string Title => offer.IsOwnFiles ? "The project's own files" : offer.File.File;
    public string Facts => string.Join(", ", new[]
    {
        offer.Kind switch { OfferKind.Mod => "Mod", OfferKind.Program => "Program without a setup", _ => "Setup program" },
        offer.File.Version.Length > 0 && char.IsDigit(offer.File.Version[0]) ? $"version {offer.File.Version}" : offer.File.Version,
        (offer.IsOwnFiles ? "up to " : "") + Files.Size(offer.File.Size), $"{offer.File.Published.ToLocalTime():d MMM yyyy}",
    }.Where(t => t.Length > 0));
}

/// <summary>Takes the link of a GitHub project and shows what can be installed from it.</summary>
public sealed class LinkSheet : Sheet
{
    private readonly AppModel _model;
    private CancellationTokenSource _looking = new();

    public LinkSheet(AppModel model, bool forTools, string link)
    {
        (_model, ForTools) = (model, forTools);
        Link = link;
        _ = Result.Task.ContinueWith(_ => _looking.Cancel(), TaskScheduler.Default);
    }

    public bool ForTools { get; }
    public string Hint => "Feather finds the right file by itself, for mods and for programs.";
    public string Link { get; set { if (Set(ref field, value)) _ = Look(); } } = "";
    public bool IsLooking { get; private set => Set(ref field, value); }
    public string? Problem { get; private set => Set(ref field, value); }
    /// <summary>The page to open when nothing could be installed from it.</summary>
    public string? Page { get; private set => Set(ref field, value); }
    public bool IsEmpty => Link.Trim().Length == 0;
    public LinkedProject? Found { get; private set { if (Set(ref field, value)) Raise(""); } }
    public string Title => Front?.Title ?? Found?.Name ?? "";
    public string What => Found?.What is { Length: > 0 } what ? what : Front?.What ?? "";
    public Front? Front { get; private set { if (Set(ref field, value)) { Raise(nameof(Title)); Raise(nameof(What)); } } }
    public ImageSource? Picture { get; private set => Set(ref field, value); }
    public IReadOnlyList<OfferRow> Offers { get; private set => Set(ref field, value); } = [];
    public bool HasOffers => Offers.Count > 0;
    public bool HasChoice => Offers.Count > 1;
    public OfferRow? Chosen { get; set { if (Set(ref field, value)) { Raise(nameof(Yes)); Raise(nameof(CanGo)); Raise(nameof(Note)); } } }
    public bool CanGo => Chosen is not null;
    public string Yes => Chosen?.Offer.Kind is OfferKind.Setup or OfferKind.ZippedSetup ? "Download and open" : "Install";

    /// <summary>What happens next, and what Feather can't vouch for.</summary>
    public string Note => Chosen?.Offer is not { } offer ? "" : string.Join(" ", new[]
    {
        offer.Kind switch
        {
            OfferKind.Mod => "Feather checks what's in it before it goes in your library.",
            OfferKind.Program => "It goes in your Feather folder and on your Tools list. Only go on if you trust its maker.",
            _ => "Its setup opens once it's here, and it goes on your Tools list. Only go on if you trust its maker.",
        },
        offer.IsOwnFiles || offer.HasChecksum ? "" : "GitHub has no checksum for this file, so Feather can only check its size.",
    }.Where(t => t.Length > 0));

    private async Task Look()
    {
        _looking.Cancel();
        _looking = new();
        var cancel = _looking.Token;
        (Problem, Page, Offers, Chosen, Front, Picture, Found, IsLooking) = (null, null, [], null, null, null, null, false);
        Raise(nameof(IsEmpty));
        if (IsEmpty) return;
        if (RepoLink.Read(Link) is not { } link)
        {
            Problem = "That isn't the link of a GitHub project. One looks like github.com/maker/project.";
            return;
        }
        IsLooking = true;
        try
        {
            await Task.Delay(200, cancel); // Someone may be typing it.
            var found = await Task.Run(() => _model.LookAtLink(link, ForTools, cancel), cancel);
            if (cancel.IsCancellationRequested) return;
            Offers = [.. found.Offers.Select(o => new OfferRow(o))];
            Chosen = Offers.FirstOrDefault();
            Found = found;
            (Problem, Page) = (found.Problem, found.Problem is null ? null : found.Page);
            IsLooking = false;
            var front = await _model.FrontOf(found, cancel);
            if (cancel.IsCancellationRequested) return;
            (Front, Picture) = front;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { /* Another link took its place. */ }
        catch (Exception e) when (!cancel.IsCancellationRequested && e is IOException or InvalidDataException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            (Problem, Page) = (e is System.Text.Json.JsonException or KeyNotFoundException ? "GitHub sent an answer Feather can't read. Try again later." : AppModel.Explain(e), link.Page);
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsLooking = false;
        }
    }
}

/// <summary>Mods and tools that are installed by pasting the link of their GitHub project.</summary>
public sealed partial class AppModel
{
    private readonly Links _links;

    /// <summary>The link someone just copied, or null when it's something else. Checks put their own in its place.</summary>
    internal static Func<string?> Copied { get; set; } = () =>
    {
        try { return System.Windows.Clipboard.ContainsText() && System.Windows.Clipboard.GetText() is var text && RepoLink.Read(text) is not null ? text.Trim() : null; }
        catch (ExternalException) { return null; } // Another program is using the clipboard.
    };

    internal Task<LinkedProject> LookAtLink(RepoLink link, bool forTools, CancellationToken cancel) =>
        link.Repo.Equals(Repo, StringComparison.OrdinalIgnoreCase) ? throw new InvalidDataException("That's Feather itself. When there's a newer one, a button at the top says so.") : _links.Look(link, forTools, cancel);

    /// <summary>The project's own picture and title, from its front page.</summary>
    internal async Task<(Front Front, ImageSource? Picture)> FrontOf(LinkedProject project, CancellationToken cancel)
    {
        var mod = project.Offers.FirstOrDefault(o => o is { Kind: OfferKind.Mod, IsOwnFiles: false });
        var pick = new Pick(project.Repo, project.Name, project.By, project.What, project.Page, project.Repo, mod is null ? null : GitHub.PatternFor(mod.File.File), Team: project.Team, Tag: project.Tag);
        var front = await Task.Run(() => _picks.Look(pick, IsGoodPicture, cancel), cancel);
        return (front, front.Picture is { } file ? await Task.Run(() => Pictures.Read(file, 640), cancel) : null);
    }

    /// <summary>Asks for a link, shows what's behind it, and installs what was chosen.</summary>
    /// <param name="link">The link, when it's known already. Otherwise the one that was copied, if any.</param>
    public async Task PasteLink(bool forTools, string? link = null)
    {
        var sheet = new LinkSheet(this, forTools, link ?? Copied() ?? "");
        if (!await Ask(sheet) || sheet is not { Found: { } project, Chosen.Offer: { } offer }) return;
        if (offer.Kind == OfferKind.Mod) await InstallMod(sheet.Title, project, offer);
        else await InstallTool(sheet.Title, project, offer);
    }

    private async Task InstallMod(string name, LinkedProject project, Offer offer)
    {
        var job = Begin($"Downloading {name}");
        using var cancel = new CancellationTokenSource();
        (job.ActionLabel, job.Action) = ("Cancel", cancel.Cancel);
        var folder = Path.Combine(_env.Data, "downloads", "links", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, Path.GetFileName(offer.File.File));
            await GitHub.Download(offer.File, file, new Progress<double>(p => { if (job.ActionLabel is not null) job.Progress = p; }), cancel.Token, offer.IsOwnFiles ? -1 : offer.File.Size);
            (job.ActionLabel, job.Action) = (null, null);
            Jobs.Remove(job);
            foreach (var id in await Receive([file], isChosen: true))
                Remember(id, c => (c.Page, c.Release, c.Asset) = (project.Page, offer.IsOwnFiles ? null : offer.File.Version, offer.IsOwnFiles ? null : GitHub.PatternFor(offer.File.File)));
            _state.Save(_env);
            await CheckUpdates();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Jobs.Remove(job);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            (job.ActionLabel, job.Action) = (null, null);
            Fail(job, Explain(e));
        }
        finally
        {
            try { if (Directory.Exists(folder)) Files.DeleteTree(folder); }
            catch (Exception busy) when (busy is IOException or UnauthorizedAccessException) { /* A virus scanner may still hold it. It's only a spare copy. */ }
        }
    }

    private async Task InstallTool(string name, LinkedProject project, Offer offer)
    {
        await LoadTools();
        (Screen, Group) = (Screen.Tools, ToolGroups[0]);
        // One that Feather knows already keeps its place, and everything that's known about it.
        if (ToolRows.FirstOrDefault(r => !r.IsLinked && project.Repo.Equals(r.Tool.Repo, StringComparison.OrdinalIgnoreCase)) is { } listed)
        {
            await InstallTool(listed);
            return;
        }
        var id = Tools.IdFor(project.Repo);
        var isNew = !_state.LinkedTools.TryGetValue(id, out var linked);
        linked ??= _state.LinkedTools[id] = new LinkedTool();
        var kind = offer.Kind switch { OfferKind.Setup => ToolKind.Setup, OfferKind.ZippedSetup => ToolKind.ZippedSetup, _ => ToolKind.Portable };
        (linked.Repo, linked.Name, linked.What, linked.Team, linked.Asset, linked.Kind) = (project.Repo, name, project.What, project.Team, GitHub.PatternFor(offer.File.File), kind);
        var row = ToolRows.FirstOrDefault(r => r.Tool.Id == id);
        if (row is null) ToolRows.Insert(0, row = new ToolRow(Tools.ToolFor(id, linked), null, this));
        row.Newest = offer.File;
        _ = LoadPicture(row);
        ToolView.Refresh();
        if (!await InstallLinked(row, offer.File) && isNew)
        {
            // Nothing came of it, so it doesn't stay on the list.
            _state.LinkedTools.Remove(id);
            ToolRows.Remove(row);
        }
        _state.Save(_env);
        await FindInstalled();
    }

    /// <summary>Downloads a linked tool and puts it in place or opens its setup. True when that worked.</summary>
    private async Task<bool> InstallLinked(ToolRow row, Release release)
    {
        var linked = _state.LinkedTools[row.Tool.Id];
        var done = false;
        (row.Progress, row.Busy) = (0, true);
        await Try(async () =>
        {
            await _tools.Install(linked, release, new Progress<double>(p => row.Progress = p));
            row.Tool = Tools.ToolFor(row.Tool.Id, linked);
            done = true;
            Say(linked.Kind == ToolKind.Portable ? $"{row.Name} is ready." : $"The {row.Name} installer is open. Follow its steps to finish.");
        });
        row.Busy = false;
        return done;
    }

    /// <summary>Looks again when someone comes back to the window, because a setup may have finished meanwhile.</summary>
    public void CameBack()
    {
        if (Loaded && Screen == Screen.Tools && ToolRows.Count > 0) _ = Try(FindInstalled);
    }
}
