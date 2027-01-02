#if DEBUG
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Threading;
using Feather.Controls;

namespace Feather;

/// <summary>--part speed: how quick Feather is with a large library, what it keeps in memory, and what it uses while nothing happens.</summary>
internal static partial class Probe
{
    private static async Task TrySpeed(Kit kit)
    {
        var (model, window) = (kit.Model, kit.Window);
        var me = Process.GetCurrentProcess();
        kit.Note($"      startup: {string.Join(", ", Steps.Select(s => $"{s.Text} at {s.Ms} ms"))}");

        static Task Settled() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
        long Held()
        {
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            me.Refresh();
            return me.PrivateMemorySize64 >> 20;
        }
        Dictionary<int, double> Threads()
        {
            me.Refresh();
            var all = new Dictionary<int, double>();
            foreach (ProcessThread thread in me.Threads)
                try { all[thread.Id] = thread.TotalProcessorTime.TotalMilliseconds; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* It just ended. */ }
            return all;
        }
        async Task<string> Idle(int seconds)
        {
            await Task.Delay(3000);
            var (before, clock) = (Threads(), Stopwatch.StartNew());
            await Task.Delay(seconds * 1000);
            var used = Threads().Select(t => (t.Key, Used: t.Value - before.GetValueOrDefault(t.Key))).OrderByDescending(t => t.Used).ToList();
            double Part(double ms) => ms / clock.Elapsed.TotalMilliseconds * 100;
            return $"{Part(used.Sum(t => t.Used)):0.00}% of one core (interface {Part(used.Where(t => t.Key == GetCurrentThreadId()).Sum(t => t.Used)):0.00}%, others {string.Join(", ", used.Where(t => t.Key != GetCurrentThreadId() && t.Used > 0).Take(3).Select(t => $"{Part(t.Used):0.00}%"))})";
        }

        await Task.Delay(2500);
        var start = Held();
        kit.Note($"      memory after starting: {start} MB, {GC.GetTotalMemory(false) >> 20} MB of it Feather's own objects, {model.Addons.Count} mods");

        foreach (var round in new[] { "first", "again" })
        {
            var times = new List<string>();
            foreach (var screen in new[] { Screen.Library, Screen.Browse, Screen.Studios, Screen.Tune, Screen.Clean, Screen.Tools, Screen.Fly })
            {
                var clock = Stopwatch.StartNew();
                model.Screen = screen;
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                times.Add($"{screen} {clock.ElapsedMilliseconds}");
                await Task.Delay(round == "first" ? 700 : 300);
            }
            kit.Note($"      opening each page, {round}, in ms: {string.Join(", ", times)}");
        }

        model.Screen = Screen.Library;
        await Task.Delay(800);
        kit.Note($"      idle on Library: {await Idle(6)}");
        var list = Descendants<ListBox>(window).Single(l => l.IsVisible && l.Items.Count == model.AddonView.Cast<object>().Count() && l.Name == "Items");
        var scroll = Descendants<ScrollViewer>(list).First();
        var (slowest, whole, steps) = (0L, Stopwatch.StartNew(), 0);
        for (var at = 0.0; at < scroll.ScrollableHeight; at += list.ActualHeight * 0.8, steps++)
        {
            var clock = Stopwatch.StartNew();
            scroll.ScrollToVerticalOffset(at);
            window.UpdateLayout();
            slowest = Math.Max(slowest, clock.ElapsedMilliseconds);
            await Settled();
            if (whole.ElapsedMilliseconds > 25000) break;
        }
        await Task.Delay(1500);
        kit.Note($"      scrolled past every mod in {steps} steps, the slowest {slowest} ms; memory now {Held()} MB");

        foreach (var word in new[] { "t", "te", "0042", "" })
        {
            var clock = Stopwatch.StartNew();
            model.Search = word;
            window.UpdateLayout();
            kit.Note($"      searching for \"{word}\": {clock.ElapsedMilliseconds} ms");
            await Task.Delay(300);
        }
        for (var i = 0; i < 2; i++)
        {
            var (row, clock) = (model.Addons[10], Stopwatch.StartNew());
            var was = row.IsOn;
            row.IsOn = !was;
            await Until(() => row.IsOn != was, 200);
            await Settled();
            kit.Note($"      switching a mod {(was ? "off" : "on")}: {clock.ElapsedMilliseconds} ms");
        }

        model.Screen = Screen.Fly;
        await Task.Delay(1500);
        kit.Note($"      idle on Home: {await Idle(6)}");
        window.Hide();
        App.Settle();
        kit.Note($"      idle by the clock: {await Idle(6)}, {Held()} MB");
        window.Show();
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")] private static partial int GetCurrentThreadId();
}
#endif
