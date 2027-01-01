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

    private static TextBlock Note(string text)
    {
        var note = Caption(text);
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        note.IsTextSelectionEnabled = true;
        return note;
    }

    private static TextBlock TitleText(string text)
    {
        var heading = Heading(text);
        heading.TextWrapping = TextWrapping.Wrap;
        heading.TextTrimming = TextTrimming.None;
        heading.IsTextSelectionEnabled = true;
        return heading;
    }

    private static StackPanel Facts(params (string Name, string Value)[] readings)
    {
        var panel = new StackPanel { Spacing = 5 };
        foreach (var (name, value) in readings)
        {
            var field = RustyUi.Cell(value, true);
            field.TextWrapping = TextWrapping.Wrap;
            field.TextTrimming = TextTrimming.None;
            field.IsTextSelectionEnabled = true;
            panel.Children.Add(RustyUi.Cells((Note(name), 1.2), (field, 1)));
        }
        return panel;
    }

    private static Grid DurationBar(string name, JsonElement time, double peak)
    {
        var meter = new ProgressBar { Maximum = Math.Max(1, peak), Value = Number(time) ?? 0,
            VerticalAlignment = VerticalAlignment.Center, Visibility = ShowIf(Number(time).HasValue) };
        AutomationProperties.SetName(meter, $"{name}: {Millis(time)}");
        return RustyUi.Cells((Note(name), 1.4), (meter, 1), (RustyUi.Cell(Millis(time), true), 1.1));
    }

    private sealed record Column(string Name, double Weight, bool Numeric = true);

    // Build cells only for realized containers; imports can contain thousands of events.
    private sealed partial class TimingList : ListView
    {
        private sealed record Entry(string[] Fields);
        private readonly Column[] columns;
        public Grid Labels { get; }

        public TimingList(string name, params Column[] columns)
        {
            this.columns = columns;
            ItemContainerStyle = StyleFor("ResultItem");
            MaxHeight = 360;
            AutomationProperties.SetName(this, name);
            Labels = Cells(columns.Select(c => c.Name).ToArray(), true);
            Labels.Margin = new Thickness(12, 0, 14, 0);
        }

        public void Fill(IEnumerable<string[]> rows) => ItemsSource = rows.Select(fields => new Entry(fields)).ToArray();

        private Grid Cells(string[] values, bool header) => RustyUi.Cells(columns.Select((column, i) =>
        {
            var field = RustyUi.Cell(values[i], column.Numeric, header);
            field.TextWrapping = TextWrapping.Wrap;
            field.MaxLines = 2;
            return ((FrameworkElement)field, column.Weight);
        }).ToArray());

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is not ListViewItem container || item is not Entry row) return;
            container.Content = Cells(row.Fields, false);
            string text = string.Join("   •   ", columns.Select((c, i) => $"{c.Name}: {row.Fields[i]}"));
            AutomationProperties.SetName(container, text);
            ToolTipService.SetToolTip(container, text);
        }
    }

    private static (ScrollViewer Page, Grid Panes) Workspace(FrameworkElement tools, TimingList list, ScrollViewer details,
        FrameworkElement empty, double weight = 1.05)
    {
        var panes = RustyUi.Pair(Card(Stack(list.Labels, list)), details, 810, weight);
        var page = new ScrollViewer { Content = Stack(tools, empty, panes) };
        void Fit()
        {
            double room = Math.Clamp(page.ActualHeight - tools.ActualHeight - 12, 310, 960);
            list.MaxHeight = room - 64;
            details.MaxHeight = panes.ActualWidth >= 810 ? room : double.PositiveInfinity;
        }
        page.SizeChanged += (_, _) => Fit();
        tools.SizeChanged += (_, _) => Fit();
        panes.SizeChanged += (_, _) => Fit();
        return (page, panes);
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
        var report = Stack(RustyUi.Empty("\uE81C", "Inspect startup timings",
            "Read this PC’s Diagnostics-Performance log, or open or drop a Boot JSON export or event XML file from one computer."),
            RustyUi.Pair(
                RustyUi.Inset(Stack(Heading("On this PC"), Body("Read up to 1,500 recent events on demand. No tracing or service is installed."))),
                RustyUi.Inset(Stack(Heading("Saved reports"), Body("Use XML rather than EVTX. Imports are limited to 24 MiB and 5,000 relevant events."))), 620));
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var status = Note("");
        status.Visibility = Visibility.Collapsed;
        var coverage = Body("Open a report or read this PC to see event coverage.");
        var commands = RustyUi.Toolbar();
        var overview = new ScrollViewer();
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
        var export = RustyUi.Toolbar(json, csv);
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
                overview.ChangeView(null, 0, null);
                progress.Visibility = status.Visibility = Visibility.Visible;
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
                status.Visibility = ShowIf(status.Text.Length > 0);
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

        overview.Content = Stack(status, progress, cancel, report);
        AddPage("Overview", "\uE9D2", overview, commands: commands);
        AddBrowser(false);
        AddComparison();
        AddBrowser(true);
        AddPage("Guide", "\uE946", new ScrollViewer { Content = Stack(
            Card(Stack(Heading("Event coverage"), coverage)),
            RustyUi.Pair(
                Card(Stack(Heading("Compare similar startups"), Body("Event 100 measures startup, not firmware time. Main path reaches the desktop; post-boot includes activity after sign-in. Fast Startup, updates and the work you begin right away can affect the results. Subphases overlap."),
                    Heading("Linking delays"), Body("An app (101), driver (102) or service (103) needs a unique activity ID, an incident near the boot start, or a unique matching startup window. Log time alone cannot link a delay. Extra time is not guaranteed time saved."))),
                Card(Stack(Heading("Open and save"), Body("Import one PC’s XML or Boot JSON, not an EVTX file. JSON retains identifiers, names, versions and UTC times. CSV includes all startup timings in milliseconds, with blanks for missing values."),
                    Heading("Keyboard shortcuts"), Facts(("Read this PC", "F5 or Ctrl+R"), ("Open", "Ctrl+O"),
                        ("Export JSON", "Ctrl+E"), ("Search", "Ctrl+F"), ("Switch views", "Ctrl+1–5")))), 680)) });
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
            Border Tile(string label, string field, string hint) => RustyUi.Metric(label, Seconds(latest.GetProperty(field)), hint);
            report.Children.Add(RustyUi.Tiles(new[] { Tile("Latest total", "total", "Windows event 100"),
                Tile("Main path", "main", "Reaching the desktop"), Tile("Post-boot", "post", "Settling after sign-in") }, 190, 3));
            var delta = data.GetProperty("change");
            var prior = Number(delta) != null
                ? $"{Change(delta)} compared with the prior median of {Seconds(data.GetProperty("prior"))} ({data.GetProperty("measured")} measured among the previous five starts)."
                : "The latest total and at least one prior total are needed for a comparison.";
            var latestCard = Stack(TitleText($"{latest.GetProperty("time")} UTC"), Body(prior));
            var flags = RustyUi.Toolbar();
            if (Yes(latest.GetProperty("logged"))) flags.Children.Add(RustyUi.Badge("Log time only"));
            if (Yes(latest.GetProperty("flagged"))) flags.Children.Add(RustyUi.Badge("Windows flagged degradation"));
            if (Yes(latest.GetProperty("installed"))) flags.Children.Add(RustyUi.Badge("After installation"));
            if (flags.Children.Count > 0) latestCard.Children.Add(flags);
            if (Number(latest.GetProperty("main")) is double main && Number(latest.GetProperty("post")) is double post)
                latestCard.Children.Add(Note(post > main ? "Settling took longer than the main path. Look for recurring startup delays." :
                    "The main path took at least as long as settling. Compare initialization and sign-in timings before attributing the delay."));
            latestCard.Children.Add(RustyUi.Toolbar(ActionButton("Inspect latest", () => InspectBoot(_boots.Length - 1), true), ActionButton("Startup impact", () =>
            {
                GoTo(3);
                return Task.CompletedTask;
            })));
            var series = Choose("Recent startups", "Total time", "Main path", "Post-boot", "Main path + post-boot");
            var chart = new Grid { Height = 118, ColumnSpacing = 2 };
            var legend = Note("");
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
                        Height = Math.Max(1, 112 * value / Math.Max(peak, 1)),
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
            report.Children.Add(RustyUi.Pair(Card(latestCard), Card(Stack(series, chart, legend)), 775, .82));
        }
        else
        {
            report.Children.Add(RustyUi.Empty("\uE81C", "No event 100 timings",
                "Only startup delays were reported. Windows may not retain every startup."));
            report.Children.Add(ActionButton("Review startup impact", () => { GoTo(3); return Task.CompletedTask; }));
        }
        var counts = Facts(("Skipped records", data.GetProperty("skipped").ToString()),
            ("Unmatched observations", data.GetProperty("unlinked").ToString()));
        if (Yes(data.GetProperty("limited"))) counts.Children.Add(Note("The query reached its event limit. Older starts may be missing."));
        report.Children.Add(Card(RustyUi.Pair(Stack(Heading("Report coverage"), counts),
            Stack(Heading("Save history"), Note("Readings stay in memory until replaced or closed. JSON includes times, event identifiers, names, publishers and versions. CSV contains boot timings in milliseconds; blanks mean unavailable.")), 620)));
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
        string title = impact ? "Startup impact" : "History";
        var list = impact
            ? new TimingList(title, new("Item", 1.65, false), new("Kind", .85, false), new("Starts", .68), new("Peak extra", 1.05))
            : new TimingList(title, new("Startup · UTC", 1.95, false), new("Boot #", .8), new("Total", 1));
        var detail = new ScrollViewer();
        var message = Note("");
        var clear = new Button { Content = "Clear filters" };
        var tools = Card(Stack(RustyUi.Tiles(new FrameworkElement[] { filter, kind, order }, 190, 3), Row(recurring, message, clear)));
        var empty = Stack();
        var (page, panes) = Workspace(tools, list, detail, empty);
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
            list.Fill(current.Select(row => impact
                ? new[] { row.GetProperty("name").ToString(), row.GetProperty("kind").ToString(),
                    row.GetProperty("linked").ToString(), Seconds(row.GetProperty("peak")) }
                : new[] { row.GetProperty("time").ToString(), ValueOrDash(row.GetProperty("number")), Seconds(row.GetProperty("total")) }));
            panes.Visibility = message.Visibility = ShowIf(current.Length > 0);
            empty.Visibility = ShowIf(current.Length == 0);
            message.Text = impact ? $"{current.Length:N0} items   •   Peak extra time is not guaranteed time saved." :
                $"{current.Length:N0} starts   •   Compare similar restarts and sign-ins.";
            if (current.Length > 0)
            {
                int index = Math.Max(0, Array.FindIndex(current, item => Id(item) == select));
                list.SelectedIndex = index;
                if (select.HasValue) list.ScrollIntoView(list.SelectedItem);
            }
            else
            {
                empty.Children.Clear();
                bool missing = _reportVersion == 0 || (impact ? _groups : _boots).Length == 0;
                empty.Children.Add(RustyUi.Empty(impact ? "\uE945" : "\uE81C", missing
                    ? (impact ? "No startup impacts loaded" : "No startup timings loaded") : "No matching events",
                    missing ? $"Open or read a report with {(impact ? "event 101–103 observations" : "event 100 timings")} on Overview."
                        : "Try another search or clear the filters."));
                if (missing) empty.Children.Add(ActionButton("Go to Overview", () => { GoTo(0); return Task.CompletedTask; }));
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
        var panel = Stack(TitleText($"{row.GetProperty("time")} UTC"),
            Note($"Event 100   •   {(Yes(row.GetProperty("logged")) ? "Log time only" : "Boot start")}   •   Record {ValueOrDash(row.GetProperty("record"))}"),
            Facts(("Startup apps", ValueOrDash(row.GetProperty("apps"))), ("Flagged", ValueOrDash(row.GetProperty("flagged"))),
                ("Post-install", ValueOrDash(row.GetProperty("installed")))));
        if (row.GetProperty("activity").GetString() is string activity) panel.Children.Add(Note($"Activity   {activity}"));
        if (_boots.Length > 1)
            panel.Children.Add(RustyUi.Toolbar(ActionButton("Set baseline A", () =>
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
        if (timings.Length > 0)
        {
            double max = timings.Max(t => t.GetProperty("ms").GetDouble());
            panel.Children.Add(Heading("Recorded phases"));
            panel.Children.Add(Note("Durations can overlap. Do not sum the subphases."));
            foreach (var t in timings)
                panel.Children.Add(DurationBar(t.GetProperty("name").ToString(), t.GetProperty("ms"), max));
        }
        else panel.Children.Add(Note("No phase timings were recorded for this startup."));
        Observations(panel, data.GetProperty("observations"), false);
        return panel;
    }

    private StackPanel ImpactDetails(JsonElement row, JsonElement data)
    {
        var panel = Stack(TitleText(row.GetProperty("name").ToString()),
            Note($"{row.GetProperty("kind")}   •   Event {row.GetProperty("event")}\n{row.GetProperty("friendly")}   {row.GetProperty("publisher")}"),
            Facts(("Peak extra", Millis(row.GetProperty("peak"))), ("Median extra", Millis(row.GetProperty("median"))),
                ("Observations", row.GetProperty("count").ToString()), ("Linked starts", row.GetProperty("linked").ToString())),
            Note("Windows reports degradation, not a diagnosis. Matching names can refer to different installations."));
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
        var list = new TimingList("Delay observations", new(link ? "Time · UTC" : "Name", 1.75, false),
            new("Extra", 1)) { MaxHeight = 190 };
        list.Fill(items.Select(i => new[] { i.GetProperty(link ? "time" : "name").ToString(), Millis(i.GetProperty("extra")) }));
        var detail = Stack();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var item = items[list.SelectedIndex];
            detail.Children.Clear();
            detail.Children.Add(TitleText(item.GetProperty("name").ToString()));
            detail.Children.Add(Note($"{item.GetProperty("time")} UTC {(Yes(item.GetProperty("logged")) ? "(log time)" : "")}\nEvent {item.GetProperty("event")}   •   Record {ValueOrDash(item.GetProperty("record"))}"));
            detail.Children.Add(Body($"{item.GetProperty("friendly")}\n{item.GetProperty("publisher")}   {item.GetProperty("version")}".Trim()));
            detail.Children.Add(Facts(("Total", Millis(item.GetProperty("total"))), ("Extra", Millis(item.GetProperty("extra")))));
            detail.Children.Add(Note(item.GetProperty("evidence").GetString() ?? "No unique boot match"));
            if (item.GetProperty("activity").GetString() is string activity) detail.Children.Add(Note($"Activity   {activity}"));
            if (link && item.GetProperty("boot").ValueKind == JsonValueKind.Number)
                detail.Children.Add(ActionButton("Inspect linked startup", () => InspectBoot(item.GetProperty("boot").GetInt32())));
        };
        panel.Children.Add(list.Labels);
        panel.Children.Add(list);
        panel.Children.Add(RustyUi.Inset(detail));
        list.SelectedIndex = 0;
    }

    private void AddComparison()
    {
        var a = Choose("A  ·  Baseline");
        var b = Choose("B  ·  Target");
        var mode = Choose("Measure", "Startup phases", "Linked peak extra time");
        var changed = new CheckBox { Content = "Only changed timings" };
        var list = new TimingList("Startup timing differences",
            new("Timing", 1.75, false), new("A", 1), new("B", 1), new("B − A", 1.15));
        var details = new ScrollViewer();
        var hint = Note("");
        var swap = new Button { Content = "Swap" };
        var selectors = RustyUi.Pair(a, b, 645);
        mode.MinWidth = 215;
        mode.Header = null;
        AutomationProperties.SetName(mode, "Measure");
        var filters = RustyUi.Toolbar(mode, changed, swap);
        var tools = Card(Stack(selectors, filters, hint));
        var empty = Stack();
        var (view, panes) = Workspace(tools, list, details, empty, 1.42);
        JsonElement[] rows = [];
        JsonElement comparison = default;
        bool setting = false;
        int version = 0;
        void Display()
        {
            list.ItemsSource = null;
            details.Content = null;
            panes.Visibility = empty.Visibility = Visibility.Collapsed;
            if (comparison.ValueKind != JsonValueKind.Object || mode.SelectedIndex < 0) return;
            rows = comparison.GetProperty(mode.SelectedIndex == 0 ? "phases" : "items").EnumerateArray()
                .Where(row => changed.IsChecked != true || Number(row.GetProperty("a")) != Number(row.GetProperty("b"))).ToArray();
            hint.Text = "B minus A. Positive means slower. Missing readings are not zero; timings can overlap.";
            if (rows.Length == 0)
            {
                empty.Children.Clear();
                empty.Children.Add(RustyUi.Empty("\uE8AB", "No matching differences",
                    changed.IsChecked == true ? "Turn off “Only changed timings” to see all readings."
                        : "Choose another pair of startups or a different measure."));
                empty.Visibility = Visibility.Visible;
                return;
            }
            panes.Visibility = Visibility.Visible;
            list.Fill(rows.Select(row => new[] { row.GetProperty("label").ToString(), Seconds(row.GetProperty("a")),
                Seconds(row.GetProperty("b")), Change(row.GetProperty("delta")) }));
            list.SelectedIndex = 0;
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
            double peak = Math.Max(Number(r.GetProperty("a")) ?? 0, Number(r.GetProperty("b")) ?? 0);
            var panel = Stack(TitleText(r.GetProperty("label").ToString()),
                DurationBar("Baseline A", r.GetProperty("a"), peak), DurationBar("Target B", r.GetProperty("b"), peak),
                RustyUi.Badge($"B − A    {Change(r.GetProperty("delta"))}"),
                Note(Number(r.GetProperty("percent")) is double pct ? $"{pct:+0.0;-0.0;0.0}% relative to A" : "Relative change needs both timings and a nonzero baseline."));
            if (r.TryGetProperty("field", out var field)) panel.Children.Add(Note($"Event 100   •   {field}"));
            if (Number(r.GetProperty("delta")) is double delta) panel.Children.Add(Facts(("Exact change", $"{delta:+#,0;-#,0;0} ms")));
            if (r.TryGetProperty("counts", out var counts))
            {
                panel.Children.Add(Facts(("Observations · A", counts[0].ToString()), ("Observations · B", counts[1].ToString())));
                panel.Children.Add(ActionButton("Review all observations", () =>
                {
                    _inspectGroup = r.GetProperty("group").GetInt32();
                    GoTo(3);
                    return Task.CompletedTask;
                }));
            }
            details.Content = Card(panel);
            details.ChangeView(null, 0, null);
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
            tools.Visibility = ShowIf(enabled);
            panes.Visibility = Visibility.Collapsed;
            empty.Visibility = ShowIf(!enabled);
            if (!enabled)
            {
                empty.Children.Clear();
                empty.Children.Add(RustyUi.Empty("\uE8AB", "Two startups are needed",
                    "Open or read a history with at least two event 100 records on Overview."));
                empty.Children.Add(ActionButton("Go to Overview", () => { GoTo(0); return Task.CompletedTask; }));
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