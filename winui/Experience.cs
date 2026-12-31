using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private JsonElement[] _boots = [], _groups = [];
    private int _baseline, _target, _reportVersion;
    private int? _inspectBoot, _inspectGroup;
    private readonly Dictionary<int, TextBox> _search = [];

    private static StackPanel Stack(params UIElement[] children)
    {
        var box = new StackPanel { Spacing = 10 };
        foreach (var child in children) box.Children.Add(child);
        return box;
    }

    private static StackPanel Line(params UIElement[] children)
    {
        var box = Stack(children);
        box.Orientation = Orientation.Horizontal;
        return box;
    }

    private static Grid Columns(params FrameworkElement[] items)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        foreach (var item in items)
        {
            Grid.SetColumn(item, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(item);
        }
        return grid;
    }

    private static Grid Panel(FrameworkElement controls, FrameworkElement body)
    {
        var grid = new Grid { RowSpacing = 12 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(body, 1);
        grid.Children.Add(controls);
        grid.Children.Add(body);
        return grid;
    }

    private static TextBlock Body(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
    };

    private static ComboBox Choose(string heading, params string[] values) => new()
    {
        Header = heading, ItemsSource = values, SelectedIndex = values.Length > 0 ? 0 : -1,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static double? Number(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;
    private static string ValueOrDash(JsonElement e) => string.IsNullOrWhiteSpace(e.ToString()) ? "—" : e.ToString();
    private static string Seconds(JsonElement e) => Number(e) is double n ? $"{n / 1000:N2} s" : "N/A";
    private static string Millis(JsonElement e) => Number(e) is double n ? $"{n:N0} ms" : "N/A";
    private static string Change(JsonElement e) => Number(e) is double n ? $"{n / 1000:+0.00;-0.00;0.00} s" : "N/A";
    private static bool Yes(JsonElement e) => e.ValueKind == JsonValueKind.True;
    private static int Id(JsonElement e) => e.GetProperty("id").GetInt32();
    private static string BootTitle(JsonElement e) =>
        $"{e.GetProperty("time")}   •   {Seconds(e.GetProperty("total"))}   •   #{ValueOrDash(e.GetProperty("number"))}";

    private void BuildPages()
    {
        var report = Stack(Card(Stack(Heading("What slowed down your startup?"),
            Body("Read up to 1,500 recent Diagnostics-Performance events on this PC, or open or drop one Boot JSON export or event XML file from one computer."),
            Body("This is an on-demand, read-only query. No tracing or service is installed. For imports, choose XML rather than EVTX (24 MiB and 5,000 relevant events maximum)."))));
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var status = Body("No report loaded.");
        var coverage = Body("Open a report or read this PC to see event coverage.");
        var commands = Line();
        bool unsaved = false, stopping = false;
        var cancel = ActionButton("Cancel read", async () =>
        {
            if (stopping) return;
            stopping = true;
            status.Text = "Stopping the event query…";
            await CallAsync(new { op = "cancel" });
        });
        cancel.Visibility = Visibility.Collapsed;
        Task<bool> Discard() => ConfirmAsync("Discard this startup history?",
            "The latest Windows reading is only in memory. Export JSON to keep both timings and startup observations.", "Discard");
        CanClosePreviewAsync = async () =>
        {
            bool busy = commands.Visibility == Visibility.Collapsed;
            if (busy) Notify(cancel.Visibility == Visibility.Visible ? "Cancel the query on Overview or wait for it to finish." : "Wait for the report operation to finish before closing.");
            return !busy && (!unsaved || await Discard());
        };
        var json = ActionButton("Export JSON…", () => Export("json"));
        var csv = ActionButton("Timings CSV…", () => Export("csv"));
        var export = Line(json, csv);
        export.Visibility = Visibility.Collapsed;
        commands.Children.Add(ActionButton("Read this PC", () => Load(true), true));
        commands.Children.Add(ActionButton("Open…", () => Load(false)));
        commands.Children.Add(export);
        ReceivePathsAsync = inputs => Load(false, inputs);
        async Task Load(bool local, string[]? inputs = null)
        {
            if (commands.Visibility != Visibility.Visible) throw new InvalidOperationException("Wait for the current report operation.");
            string previous = status.Text;
            commands.Visibility = Visibility.Collapsed;
            try
            {
                if (!local && inputs is null)
                {
                    if (await OpenFileAsync(".xml", ".json") is not string path) return;
                    inputs = [path];
                }
                if (unsaved && !await Discard()) return;
                if (local) GoTo(0);
                progress.Visibility = Visibility.Visible;
                status.Text = local ? "Reading Diagnostics-Performance events 100–103…" : "Matching startup events…";
                var data = await CallAsync(new { op = local ? "read" : "open", inputs });
                while (data.TryGetProperty("phase", out var phase))
                {
                    cancel.Visibility = Visibility.Visible;
                    if (!stopping) status.Text = phase.ToString();
                    await Task.Delay(250);
                    data = await CallAsync(new { op = "progress" });
                }
                if (data.TryGetProperty("cancelled", out _))
                {
                    status.Text = previous;
                    Notify("Read cancelled. The previous report is unchanged.");
                    return;
                }
                unsaved = local;
                _reportVersion++;
                _boots = data.GetProperty("boots").EnumerateArray().ToArray();
                _groups = data.GetProperty("groups").EnumerateArray().ToArray();
                _target = Math.Max(0, _boots.Length - 1);
                _baseline = Math.Max(0, _target - 1);
                _inspectBoot = _inspectGroup = null;
                string origin = local ? "This PC" : Path.GetFileName(inputs?.FirstOrDefault()) ?? "Imported";
                status.Text = $"{origin}   •   {_boots.Length} startups   •   {data.GetProperty("impacts")} observations   •   Times in UTC";
                if (data.GetProperty("captured").GetString() is string at) status.Text += $"   •   Captured {at}";
                coverage.Text = $"{status.Text}\n{data.GetProperty("unlinked")} unmatched impacts   •   {data.GetProperty("skipped")} incomplete, duplicate or unsupported XML records" +
                    (Yes(data.GetProperty("limited")) ? "\nThe 1,500-event query limit was reached. Earlier records might be missing." : "");
                export.Visibility = Visibility.Visible;
                csv.IsEnabled = _boots.Length != 0;
                RenderOverview(report, data);
                GoTo(0);
            }
            catch
            {
                status.Text = previous;
                throw;
            }
            finally
            {
                progress.Visibility = cancel.Visibility = Visibility.Collapsed;
                stopping = false;
                commands.Visibility = Visibility.Visible;
            }
        }

        async Task Export(string format)
        {
            if (commands.Visibility != Visibility.Visible) return;
            if (_reportVersion == 0) { Notify("Read this PC or open a saved report first."); return; }
            commands.Visibility = Visibility.Collapsed;
            try
            {
                var path = await SaveFileAsync(format == "json" ? "Boot-report" : "Boot-timings", "." + format);
                if (path is null) return;
                bool replace = File.Exists(path);
                if (replace && new FileInfo(path).Length > 0 &&
                    !await ConfirmAsync("Replace this file?", $"Overwrite {path} with the selected export?", "Replace")) return;
                await CallAsync(new { op = "export", path, format, replace });
                if (format == "json") unsaved = false;
                Notify($"Saved {Path.GetFileName(path)}.", InfoBarSeverity.Success);
            }
            finally { commands.Visibility = Visibility.Visible; }
        }

        AddPage("Overview", "\uE9D2", new ScrollViewer { Content = Stack(status, progress, cancel, report) }, commands: commands);
        AddBrowser(false);
        AddComparison();
        AddBrowser(true);
        AddPage("Guide", "\uE946", new ScrollViewer { Content = Stack(
            Card(Stack(Heading("Event coverage"), coverage)),
            Card(Stack(Heading("Compare similar startups"), Body("Event 100 measures startup, not firmware time. Main path reaches the desktop; post-boot includes activity after sign-in. Fast Startup, updates and the work you begin right away can affect the results. Subphases overlap."))),
            Card(Stack(Heading("Linking delays"), Body("An app (101), driver (102) or service (103) needs a unique activity ID, an incident near the boot start, or a unique matching startup window. Log time alone cannot link a delay. Extra time is not guaranteed time saved."))),
            Card(Stack(Heading("Open and save"), Body("Import one PC’s XML or Boot JSON, not an EVTX file. JSON retains identifiers, names, versions and UTC times. CSV includes all startup timings in milliseconds, with blanks for missing values."))),
            Caption("F5 or Ctrl+R read this PC   •   Ctrl+O open   •   Ctrl+E export JSON   •   Ctrl+F search   •   Ctrl+1–5 switch views")) });
        async void ReadPc() => await GuardAsync(() => Load(true));
        AddAccelerator(VirtualKey.F5, VirtualKeyModifiers.None, ReadPc);
        AddAccelerator(VirtualKey.R, VirtualKeyModifiers.Control, ReadPc);
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, async () => await GuardAsync(() => Load(false)));
        AddAccelerator(VirtualKey.E, VirtualKeyModifiers.Control, async () => await GuardAsync(() => Export("json")));
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if (!_search.ContainsKey(hostIndex)) GoTo(1);
            var box = _search[hostIndex];
            box.Focus(FocusState.Keyboard);
            box.SelectAll();
        });
        Root.AllowDrop = true;
        Root.DragOver += (_, args) =>
        {
            if (commands.Visibility == Visibility.Visible && args.DataView.Contains(StandardDataFormats.StorageItems))
                args.AcceptedOperation = DataPackageOperation.Copy;
        };
        Root.Drop += async (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = args.GetDeferral();
            try
            {
                await GuardAsync(async () =>
                {
                    var items = await args.DataView.GetStorageItemsAsync();
                    await Load(false, items.Select(item => item.Path).ToArray());
                });
            }
            finally { deferral.Complete(); }
        };
    }

    private Task InspectBoot(int id)
    {
        _inspectBoot = id;
        GoTo(1);
        return Task.CompletedTask;
    }

    private void RenderOverview(StackPanel report, JsonElement data)
    {
        report.Children.Clear();
        if (_boots.Length > 0)
        {
            var latest = _boots[^1];
            Border Tile(string label, string field, string hint) => Card(Stack(Caption(label),
                new TextBlock { Text = Seconds(latest.GetProperty(field)), FontSize = 26 }, Body(hint)));
            report.Children.Add(Columns(Tile("Latest total", "total", "Windows event 100"),
                Tile("Main path", "main", "Reaching the desktop"), Tile("Post-boot", "post", "Settling after sign-in")));
            var delta = data.GetProperty("change");
            var prior = Number(delta) != null
                ? $"{Change(delta)} compared with the prior median of {Seconds(data.GetProperty("prior"))} ({data.GetProperty("measured")} measured among the previous five starts)."
                : "The latest total and at least one prior total are needed for a comparison.";
            string flags = (Yes(latest.GetProperty("logged")) ? "   •   Log time only" : "") +
                (Yes(latest.GetProperty("flagged")) ? "   •   Windows flagged degradation" : "") +
                (Yes(latest.GetProperty("installed")) ? "   •   After installation" : "");
            var latestCard = Stack(Heading($"{latest.GetProperty("time")} UTC"), Body(prior + flags));
            if (Number(latest.GetProperty("main")) is double main && Number(latest.GetProperty("post")) is double post)
                latestCard.Children.Add(Body(post > main ? "Settling took longer than the main path. Look for recurring startup delays." :
                    "The main path took at least as long as settling. Compare initialization and sign-in timings before attributing the delay."));
            latestCard.Children.Add(Line(ActionButton("Inspect latest", () => InspectBoot(_boots.Length - 1)), ActionButton("Startup impact", () =>
            {
                GoTo(3);
                return Task.CompletedTask;
            })));
            report.Children.Add(Card(latestCard));
            var series = Choose("Recent startups", "Total time", "Main path", "Post-boot", "Main path + post-boot");
            var chart = new Grid { Height = 92, ColumnSpacing = 3 };
            var legend = Body("");
            void Draw()
            {
                if (series.SelectedIndex < 0) return;
                bool split = series.SelectedIndex == 3;
                var field = new[] { "total", "main", "post", "main" }[series.SelectedIndex];
                var entries = _boots.TakeLast(30).ToArray();
                double? Value(JsonElement b) => Number(b.GetProperty(field)) + (split ? Number(b.GetProperty("post")) : 0);
                double peak = entries.Max(Value) ?? 0;
                chart.Children.Clear();
                chart.ColumnDefinitions.Clear();
                foreach (var entry in entries)
                {
                    var timing = entry.GetProperty(field);
                    var bar = Stack();
                    bar.Spacing = 0;
                    void Segment(double value, double opacity) => bar.Children.Add(new Border
                    {
                        Height = Math.Max(1, 88 * value / Math.Max(peak, 1)),
                        Background = (Brush)Application.Current.Resources["PreviewAccent"], Opacity = opacity
                    });
                    if (Value(entry) is null) Segment(0, .25);
                    else
                    {
                        if (split) Segment(entry.GetProperty("post").GetDouble(), .45);
                        Segment(timing.GetDouble(), 1);
                    }
                    var button = new Button
                    {
                        Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Bottom,
                        Content = bar, MinWidth = 0, MinHeight = 4, MaxWidth = 82
                    };
                    string title = $"{entry.GetProperty("time")} UTC  •  " + (split ?
                        $"Main {Millis(timing)}   •   Post-boot {Millis(entry.GetProperty("post"))}" : Millis(timing));
                    AutomationProperties.SetName(button, title);
                    ToolTipService.SetToolTip(button, title);
                    button.Click += async (_, _) => await InspectBoot(Id(entry));
                    Grid.SetColumn(button, chart.ColumnDefinitions.Count);
                    chart.ColumnDefinitions.Add(new ColumnDefinition());
                    chart.Children.Add(button);
                }
                legend.Text = $"Last {entries.Length} starts, oldest first. Select a bar for details. Faint dots indicate missing timings." +
                    (split ? "\nSolid: main path. Light: post-boot. Both required; this is not a measured total." : " Firmware time is excluded.");
            }
            series.SelectionChanged += (_, _) => Draw();
            Draw();
            report.Children.Add(Card(Stack(series, chart, legend)));
        }
        else
        {
            report.Children.Add(Card(Stack(Heading("No event 100 timings"), Body("Only startup delays were reported. Windows may not retain every startup."),
                ActionButton("Review startup impact", () => { GoTo(3); return Task.CompletedTask; }))));
        }
        report.Children.Add(Card(Stack(Heading("Report coverage"),
            Body($"{data.GetProperty("skipped")} skipped records   •   {data.GetProperty("unlinked")} observations without a unique startup match" +
                (Yes(data.GetProperty("limited")) ? "\nThe live query reached its event limit. Older starts may not be included." : "")),
            Body("History stays in memory until replaced or closed. JSON includes times, event identifiers, names, publishers and versions. CSV contains boot timings in milliseconds; blanks mean unavailable."))));
    }

    private void AddBrowser(bool impact)
    {
        var filter = new TextBox { Header = "Find", PlaceholderText = impact ? "Name or publisher" : "Date or boot number" };
        _search[impact ? 3 : 1] = filter;
        var kind = impact ? Choose("Kind", "All", "App", "Driver", "Service")
            : Choose("Show", "All", "Windows flagged", "Post-install", "Linked impact");
        var order = impact ? Choose("Order", "Peak extra time", "Most frequent")
            : Choose("Order", "Newest", "Slowest total", "Longest main", "Longest post-boot");
        var recurring = new CheckBox { Content = "Multiple boots", Visibility = ShowIf(impact) };
        var list = new ListView();
        string title = impact ? "Startup impact" : "History";
        AutomationProperties.SetName(list, title);
        var detail = new ScrollViewer();
        var message = Body("");
        var clear = new Button { Content = "Clear filters" };
        var tools = Stack(Columns(filter, kind, order), Row(recurring, message, clear));
        var panes = Columns(list, detail);
        var page = Panel(tools, panes);
        JsonElement[] current = [];
        int version = 0;
        bool resetting = false;
        void Fill(int? select = null)
        {
            if (resetting || kind.SelectedIndex < 0 || order.SelectedIndex < 0) return;
            version++;
            var query = filter.Text.Trim();
            bool Contains(JsonElement value) => value.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
            if (impact)
            {
                var items = _groups.Where(r => (kind.SelectedIndex == 0 || r.GetProperty("kind").ToString() == kind.SelectedItem.ToString())
                    && (recurring.IsChecked != true || r.GetProperty("linked").GetInt32() > 1)
                    && (Contains(r.GetProperty("name")) || Contains(r.GetProperty("friendly")) || Contains(r.GetProperty("publisher"))));
                current = (order.SelectedIndex == 0 ? items : items.OrderByDescending(r => r.GetProperty("linked").GetInt32())
                    .ThenByDescending(r => r.GetProperty("count").GetInt32())).ToArray();
            }
            else
            {
                var items = _boots.Reverse().Where(b =>
                    (Contains(b.GetProperty("time")) || Contains(b.GetProperty("number"))) && (kind.SelectedIndex switch
                    {
                        1 => Yes(b.GetProperty("flagged")),
                        2 => Yes(b.GetProperty("installed")),
                        3 => b.GetProperty("linked").GetInt32() != 0,
                        _ => true
                    }));
                current = (order.SelectedIndex == 0 ? items : items.OrderByDescending(b =>
                    Number(b.GetProperty(new[] { "", "total", "main", "post" }[order.SelectedIndex])))).ToArray();
            }
            detail.Content = null;
            list.ItemsSource = current.Select(row => impact
                ? $"{Seconds(row.GetProperty("peak"))}    {row.GetProperty("name")}   •   {row.GetProperty("kind")}"
                : BootTitle(row)).ToArray();
            message.Text = _reportVersion == 0 ? "Open or read a report on Overview first." :
                current.Length == 0 ? "No matching events. Try resetting the filters." :
                impact ? $"{current.Length} items   •   Peak extra time does not equal time you can save." :
                $"{current.Length} starts   •   UTC   •   Compare similar restarts and sign-ins.";
            if (current.Length > 0)
            {
                int index = Math.Max(0, Array.FindIndex(current, item => Id(item) == select));
                list.SelectedIndex = index;
                if (select.HasValue) list.ScrollIntoView(list.SelectedItem);
            }
        }
        list.SelectionChanged += async (_, _) => await GuardAsync(async () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= current.Length) return;
            var row = current[i];
            int generation = ++version, report = _reportVersion;
            detail.Content = Body("Loading event details…");
            var data = await CallAsync(new { op = impact ? "impact" : "boot", id = Id(row) });
            if (generation != version || report != _reportVersion) return;
            detail.Content = Card(impact ? ImpactDetails(row, data) : StartupDetails(row, data));
            detail.ChangeView(null, 0, null);
        });
        filter.TextChanged += (_, _) => Fill();
        kind.SelectionChanged += (_, _) => Fill();
        order.SelectionChanged += (_, _) => Fill();
        recurring.Click += (_, _) => Fill();
        void Reset()
        {
            resetting = true;
            filter.Text = "";
            kind.SelectedIndex = order.SelectedIndex = 0;
            recurring.IsChecked = false;
            resetting = false;
        }
        clear.Click += (_, _) => { Reset(); Fill(); };
        filter.KeyDown += (_, args) => { if (args.Key == VirtualKey.Escape) { Reset(); Fill(); } };
        var startup = ActionButton("Windows Startup Apps", async () =>
        {
            if (!await ConfirmAsync("Open this PC’s startup settings?",
                "Settings always opens on the current PC, even when inspecting an imported report. Boot will not change any startup settings.", "Open Settings")) return;
            if (!await Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps")))
                Notify("Open Windows Settings > Apps > Startup manually.", InfoBarSeverity.Warning);
        });
        int seen = 0;
        AddPage(title, impact ? "\uE945" : "\uE81C", page, () =>
        {
            int? select = impact ? _inspectGroup : _inspectBoot;
            if (impact) _inspectGroup = null; else _inspectBoot = null;
            if (select.HasValue || seen != _reportVersion)
            {
                Reset();
                seen = _reportVersion;
            }
            Fill(select);
            return Task.CompletedTask;
        }, impact ? startup : null);
    }

    private StackPanel StartupDetails(JsonElement row, JsonElement data)
    {
        var panel = Stack(Heading($"{row.GetProperty("time")} UTC"),
            Body($"Event 100   •   {(Yes(row.GetProperty("logged")) ? "Log time only" : "Boot start")}   •   Record {ValueOrDash(row.GetProperty("record"))}\nStartup apps {ValueOrDash(row.GetProperty("apps"))}   •   Flagged {ValueOrDash(row.GetProperty("flagged"))}   •   Post-install {ValueOrDash(row.GetProperty("installed"))}"));
        if (row.GetProperty("activity").GetString() is string activity) panel.Children.Add(Body($"Activity   {activity}"));
        if (_boots.Length > 1)
            panel.Children.Add(Line(ActionButton("Set baseline A", () =>
            {
                _baseline = Id(row);
                Notify($"Baseline set to {row.GetProperty("time")} UTC. Choose another startup as target B.");
                return Task.CompletedTask;
            }), ActionButton("Compare as B", () =>
            {
                _target = Id(row);
                GoTo(2);
                return Task.CompletedTask;
            })));
        var timings = data.GetProperty("phases").EnumerateArray().ToArray();
        double max = timings.Max(t => t.GetProperty("ms").GetDouble());
        panel.Children.Add(Heading("Recorded phases"));
        panel.Children.Add(Body("Durations can overlap. Do not sum the subphases."));
        foreach (var t in timings)
        {
            var ms = t.GetProperty("ms");
            string text = $"{t.GetProperty("name")}    {Millis(ms)}";
            var meter = new ProgressBar { Maximum = Math.Max(1, max), Value = ms.GetDouble() };
            AutomationProperties.SetName(meter, text);
            panel.Children.Add(Body(text));
            panel.Children.Add(meter);
        }
        Observations(panel, data.GetProperty("observations"), false);
        return panel;
    }

    private StackPanel ImpactDetails(JsonElement row, JsonElement data)
    {
        var panel = Stack(Heading(row.GetProperty("name").ToString()),
            Body($"{row.GetProperty("kind")}   •   Event {row.GetProperty("event")}\n{row.GetProperty("friendly")}   {row.GetProperty("publisher")}"),
            Body($"Peak extra   {Millis(row.GetProperty("peak"))}\nMedian extra   {Seconds(row.GetProperty("median"))}\n{row.GetProperty("count")} observations   •   {row.GetProperty("linked")} distinct linked starts"),
            Body("Windows reports degradation, not a diagnosis. Matching names can refer to different installations."));
        Observations(panel, data, true);
        return panel;
    }

    private void Observations(StackPanel panel, JsonElement observations, bool link)
    {
        var items = observations.EnumerateArray().ToArray();
        panel.Children.Add(Heading("Observations"));
        if (items.Length == 0)
        {
            panel.Children.Add(Body("No impact events uniquely matched this startup."));
            return;
        }
        var list = new ListView { MaxHeight = 176, ItemsSource = items.Select(i =>
            $"{(link ? i.GetProperty("time") : i.GetProperty("name"))}   •   {Millis(i.GetProperty("extra"))} extra").ToArray() };
        AutomationProperties.SetName(list, "Delay observations");
        var detail = Stack();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var item = items[list.SelectedIndex];
            detail.Children.Clear();
            detail.Children.Add(Body($"{item.GetProperty("name")}   •   {item.GetProperty("time")} UTC {(Yes(item.GetProperty("logged")) ? "(log time)" : "")}\nEvent {item.GetProperty("event")}   •   Record {ValueOrDash(item.GetProperty("record"))}\n{item.GetProperty("friendly")}\n{item.GetProperty("publisher")}   {item.GetProperty("version")}\nTotal {Millis(item.GetProperty("total"))}    Extra {Millis(item.GetProperty("extra"))}\n{item.GetProperty("evidence").GetString() ?? "No unique boot match"}"));
            if (item.GetProperty("activity").GetString() is string activity) detail.Children.Add(Body($"Activity   {activity}"));
            if (link && item.GetProperty("boot").ValueKind == JsonValueKind.Number)
                detail.Children.Add(ActionButton("Inspect linked startup", () => InspectBoot(item.GetProperty("boot").GetInt32())));
        };
        panel.Children.Add(list);
        panel.Children.Add(detail);
        list.SelectedIndex = 0;
    }

    private void AddComparison()
    {
        var a = Choose("A  ·  Baseline");
        var b = Choose("B  ·  Target");
        var mode = Choose("Measure", "Startup phases", "Linked peak extra time");
        var changed = new CheckBox { Content = "Only changed timings" };
        var list = new ListView();
        AutomationProperties.SetName(list, "Startup timing differences");
        var details = new ScrollViewer();
        var hint = Body("");
        var swap = new Button { Content = "Swap" };
        var selectors = Columns(a, b);
        var filters = Line(mode, changed, swap);
        var panes = Columns(list, details);
        var view = Panel(Stack(selectors, filters, hint), panes);
        JsonElement[] rows = [];
        JsonElement comparison = default;
        bool setting = false;
        int version = 0;
        void Display()
        {
            list.ItemsSource = null;
            details.Content = null;
            if (comparison.ValueKind != JsonValueKind.Object || mode.SelectedIndex < 0) return;
            rows = comparison.GetProperty(mode.SelectedIndex == 0 ? "phases" : "items").EnumerateArray()
                .Where(row => changed.IsChecked != true || Number(row.GetProperty("a")) != Number(row.GetProperty("b"))).ToArray();
            list.ItemsSource = rows.Select(row => $"{Change(row.GetProperty("delta"))}    {row.GetProperty("label")}").ToArray();
            hint.Text = rows.Length == 0 ? "No matching differences or linked observations." :
                "B minus A. Positive means slower. Missing readings are not zero; timings can overlap.";
            if (rows.Length > 0) list.SelectedIndex = 0;
        }
        async Task Compare()
        {
            if (setting || a.SelectedIndex < 0 || b.SelectedIndex < 0) return;
            int id = ++version, report = _reportVersion;
            _baseline = _boots.Length - 1 - a.SelectedIndex;
            _target = _boots.Length - 1 - b.SelectedIndex;
            comparison = default;
            Display();
            if (_target == _baseline)
            {
                hint.Text = "Choose two different startups.";
                return;
            }
            hint.Text = "Comparing timings…";
            var result = await CallAsync(new { op = "compare", first = _baseline, second = _target });
            if (version != id || report != _reportVersion) return;
            comparison = result;
            Display();
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= rows.Length) return;
            var r = rows[list.SelectedIndex];
            var panel = Stack(Heading(r.GetProperty("label").ToString()),
                Body($"Baseline A    {Millis(r.GetProperty("a"))}\nTarget B    {Millis(r.GetProperty("b"))}"),
                Heading($"B − A    {Change(r.GetProperty("delta"))}"),
                Body(Number(r.GetProperty("percent")) is double pct ? $"{pct:+0.0;-0.0;0.0}% relative to A" : "Relative change needs both timings and a nonzero baseline."));
            if (r.TryGetProperty("field", out var field)) panel.Children.Add(Body($"Event 100   •   {field}"));
            if (Number(r.GetProperty("delta")) is double delta) panel.Children.Add(Body($"Exact change    {delta:+#,0;-#,0;0} ms"));
            if (r.TryGetProperty("counts", out var counts))
            {
                panel.Children.Add(Body($"Observations   •   A: {counts[0]}   B: {counts[1]}"));
                panel.Children.Add(ActionButton("Review all observations", () =>
                {
                    _inspectGroup = r.GetProperty("group").GetInt32();
                    GoTo(3);
                    return Task.CompletedTask;
                }));
            }
            details.Content = Card(panel);
        };
        swap.Click += async (_, _) =>
        {
            setting = true;
            (a.SelectedIndex, b.SelectedIndex) = (b.SelectedIndex, a.SelectedIndex);
            setting = false;
            await GuardAsync(Compare);
        };
        a.SelectionChanged += async (_, _) => await GuardAsync(Compare);
        b.SelectionChanged += async (_, _) => await GuardAsync(Compare);
        mode.SelectionChanged += (_, _) => Display();
        changed.Click += (_, _) => Display();
        AddPage("Compare", "\uE8AB", view, async () =>
        {
            bool enabled = _boots.Length >= 2;
            selectors.Visibility = filters.Visibility = panes.Visibility = ShowIf(enabled);
            if (!enabled)
            {
                hint.Text = "Open or read a history with at least two event 100 records on Overview.";
                return;
            }
            setting = true;
            var names = _boots.Reverse().Select(BootTitle).ToArray();
            a.ItemsSource = b.ItemsSource = names;
            a.SelectedIndex = names.Length - 1 - _baseline;
            b.SelectedIndex = names.Length - 1 - _target;
            setting = false;
            await Compare();
        });
    }
}