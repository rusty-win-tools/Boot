use crate::{
    desk::{metrics, pages},
    events::Time,
    model::{Analysis, Boot, Kind, MAIN, PHASES, POST, TOTAL, median},
    plot::{Point, bars},
};
use pulse_ui::{Palette, badge, egui::*, empty, panel, property, row, section, small};
use std::cmp::Reverse;

fn seconds(ms: Option<f64>) -> String {
    ms.map(|n| format!("{:.2} s", n / 1000.))
        .unwrap_or_else(|| "—".into())
}
fn elapsed(ms: Option<u32>) -> String {
    seconds(ms.map(f64::from))
}
fn delta(a: Option<u32>, b: Option<u32>) -> String {
    a.zip(b)
        .map(|(a, b)| format!("{:+.2} s", (i64::from(b) - i64::from(a)) as f64 / 1000.))
        .unwrap_or_else(|| "—".into())
}
fn number(n: Option<u32>) -> String {
    n.map(|n| n.to_string()).unwrap_or_else(|| "—".into())
}
fn yes(v: Option<bool>) -> &'static str {
    match v {
        Some(true) => "Yes",
        Some(false) => "No",
        None => "Not reported",
    }
}
fn date(d: Time) -> String {
    d.format("%Y-%m-%d %H:%M:%S").to_string()
}
fn title(b: &Boot) -> String {
    format!("{}  ·  {}", date(b.at), elapsed(b.ms(TOTAL)))
}

fn timing_row(ui: &mut Ui, t: Palette, cells: [&str; 4], header: bool) -> Response {
    row(
        ui,
        t,
        &[
            (cells[0], 0.39, Align::Min),
            (cells[1], 0.2, Align::Max),
            (cells[2], 0.2, Align::Max),
            (cells[3], 0.21, Align::Max),
        ],
        header,
        false,
    )
}

pub enum Detail {
    Boot(usize),
    Group(usize),
    Timing(usize),
}

#[derive(Default)]
pub struct View {
    pub page: usize,
    pub detail: Option<Detail>,
    first: usize,
    second: usize,
    history_q: String,
    history_filter: usize,
    history_order: usize,
    group_q: String,
    group_filter: usize,
    recurring: bool,
    frequency: bool,
    page_ids: [usize; 3],
    detail_page: usize,
    stacked: bool,
    changed_only: bool,
}

impl View {
    pub fn new(count: usize) -> Self {
        Self {
            first: count.saturating_sub(2),
            second: count.saturating_sub(1),
            page: if count == 0 { 3 } else { 0 },
            ..Default::default()
        }
    }

    pub fn show(&mut self, ui: &mut Ui, t: Palette, a: &Analysis) {
        if self.page < 3 && a.report.boots.is_empty() {
            empty(
                ui,
                t,
                "\u{e81c}",
                "No event 100 timings",
                "Only impact records were available. See Startup impact, or open an export that includes event 100.",
            );
            return;
        }
        match self.page {
            0 => self.overview(ui, t, a),
            1 => self.history(ui, t, a),
            2 => self.compare(ui, t, a),
            3 => self.impact(ui, t, a),
            _ => guide(ui, t, Some(a)),
        }
    }

    fn overview(&mut self, ui: &mut Ui, t: Palette, a: &Analysis) {
        let boots = &a.report.boots;
        let index = boots.len() - 1;
        let last = &boots[index];
        let prior = &boots[index.saturating_sub(5)..index];
        let typical = median(prior.iter().filter_map(|b| b.ms(TOTAL)));
        metrics(
            ui,
            t,
            &[
                (
                    "Latest recorded boot",
                    elapsed(last.ms(TOTAL)),
                    "Windows event 100",
                ),
                ("Main path", elapsed(last.ms(MAIN)), "To the desktop"),
                (
                    "Post-boot",
                    elapsed(last.ms(POST)),
                    "Settling after desktop",
                ),
            ],
        );
        panel(ui, t, |ui| {
            ui.horizontal_wrapped(|ui| {
                ui.label(section(date(last.at)));
                if last.logged_only {
                    badge(ui, t, "Log time only");
                }
                if last.degraded == Some(true) {
                    badge(ui, t, "Windows flagged degradation");
                }
                if last.installed == Some(true) {
                    badge(ui, t, "After installation");
                }
            });
            if let Some((ms, mid)) = last.ms(TOTAL).zip(typical) {
                let n = prior.iter().filter(|b| b.ms(TOTAL).is_some()).count();
                let diff = f64::from(ms) - mid;
                ui.label(format!(
                    "{:+.2} s versus the prior median of {} ({n} measured in {} previous boots).",
                    diff / 1000.,
                    seconds(Some(mid)),
                    prior.len()
                ));
            } else {
                ui.label(
                    "Two or more total boot timings are needed to compare with earlier starts.",
                );
            }
            if let Some((m, p)) = last.ms(MAIN).zip(last.ms(POST)) {
                ui.label(small(t, if p > m {
                    "Settling took longer than the main path. Check recurring startup observations. Working immediately after sign-in may also extend this phase."
                } else {
                    "Most time was on the main path. Compare initialization and logon timings with another boot before blaming a startup app."
                }));
            }
            ui.horizontal_wrapped(|ui| {
                if ui.button("Inspect latest").clicked() {
                    self.detail = Some(Detail::Boot(index));
                }
                if ui.button("All timings").clicked() {
                    self.page = 1;
                }
                if ui.button("See startup impact").clicked() {
                    self.page = 3;
                }
            });
        });
        panel(ui, t, |ui| {
            ui.horizontal_wrapped(|ui| {
                ui.label(section("Last 30 recorded boots"));
                ui.selectable_value(&mut self.stacked, false, "Total");
                ui.selectable_value(&mut self.stacked, true, "Phases");
            });
            if self.stacked {
                ui.horizontal_wrapped(|ui| {
                    ui.colored_label(t.series[0], "Main path");
                    ui.colored_label(t.series[1], "Post-boot");
                    ui.label(small(t, "Both timings required · not a recalculated total"));
                });
            }
            let start = boots.len().saturating_sub(30);
            let points: Vec<_> = boots[start..]
                .iter()
                .map(|b| {
                    let (value, extra) = if self.stacked {
                        b.ms(MAIN)
                            .zip(b.ms(POST))
                            .map(|(m, p)| (Some(m), Some(p)))
                            .unwrap_or_default()
                    } else {
                        (b.ms(TOTAL), None)
                    };
                    Point {
                        label: b.at.format("%b %d · %H:%M").to_string(),
                        value: value.map(|v| f64::from(v) / 1000.),
                        extra: extra.map(|v| f64::from(v) / 1000.),
                        hint: format!(
                            "{}\nMain {}  ·  Post-boot {}",
                            title(b),
                            elapsed(b.ms(MAIN)),
                            elapsed(b.ms(POST))
                        ),
                    }
                })
                .collect();
            if let Some(i) = bars(ui, t, &points, "s") {
                self.detail = Some(Detail::Boot(i + start));
            }
            ui.label(small(t, "Oldest to newest, evenly spaced. Dots indicate missing timings. Windows does not include firmware time."));
        });
    }

    fn history(&mut self, ui: &mut Ui, t: Palette, a: &Analysis) {
        ui.horizontal_wrapped(|ui| {
            if pulse_ui::search(
                ui,
                &mut self.history_q,
                "Date or boot number · Ctrl+F",
                224.,
            )
            .changed()
            {
                self.page_ids[0] = 0;
            }
            let order = [
                "Newest",
                "Slowest total",
                "Longest main",
                "Longest post-boot",
            ];
            ComboBox::from_id_salt("history-order")
                .selected_text(order[self.history_order])
                .show_ui(ui, |ui| {
                    for (i, text) in order.iter().enumerate() {
                        if ui
                            .selectable_value(&mut self.history_order, i, *text)
                            .changed()
                        {
                            self.page_ids[0] = 0;
                        }
                    }
                });
            if ui.button("Reset").clicked() {
                self.history_q.clear();
                self.history_filter = 0;
                self.history_order = 0;
                self.page_ids[0] = 0;
            }
        });
        ui.horizontal_wrapped(|ui| {
            for (i, s) in ["All", "Windows flagged", "Post-install", "Linked impact"]
                .iter()
                .enumerate()
            {
                if ui
                    .selectable_value(&mut self.history_filter, i, *s)
                    .changed()
                {
                    self.page_ids[0] = 0;
                }
            }
        });
        let mut linked = vec![false; a.report.boots.len()];
        for link in a.links.iter().flatten() {
            linked[link.index] = true;
        }
        let q = self.history_q.trim();
        let mut indices = a
            .report
            .boots
            .iter()
            .enumerate()
            .rev()
            .filter(|(i, b)| {
                let matches = match self.history_filter {
                    1 => b.degraded == Some(true),
                    2 => b.installed == Some(true),
                    3 => linked[*i],
                    _ => true,
                };
                matches
                    && (q.is_empty() || date(b.at).contains(q) || number(b.instance).contains(q))
            })
            .collect::<Vec<_>>();
        if self.history_order > 0 {
            let key = [TOTAL, MAIN, POST][self.history_order - 1];
            indices.sort_by_key(|(_, b)| Reverse(b.ms(key)));
        }
        if indices.is_empty() {
            empty(
                ui,
                t,
                "\u{e721}",
                "No matching boots",
                "Reset the filters to see every event 100.",
            );
            return;
        }
        ui.label(small(t, format!("{} boots · Select a row for initialization phases, comparison and linked startup events. * Log time instead of start.", indices.len())));
        let range = pages(ui, t, &mut self.page_ids[0], indices.len(), 12);
        timing_row(ui, t, ["Boot · UTC", "Total", "Main", "Post-boot"], true);
        for &(i, b) in &indices[range] {
            let when = format!("{}{}", date(b.at), if b.logged_only { " *" } else { "" });
            if timing_row(
                ui,
                t,
                [
                    &when,
                    &elapsed(b.ms(TOTAL)),
                    &elapsed(b.ms(MAIN)),
                    &elapsed(b.ms(POST)),
                ],
                false,
            )
            .clicked()
            {
                self.detail = Some(Detail::Boot(i));
            }
        }
    }

    fn compare(&mut self, ui: &mut Ui, t: Palette, a: &Analysis) {
        let boots = &a.report.boots;
        if boots.len() < 2 {
            empty(
                ui,
                t,
                "\u{e8ab}",
                "Need another recorded boot",
                "A comparison needs two event 100 records. Read again after a normal restart or import a longer history.",
            );
            return;
        }
        for (tag, selected) in [
            ("A · Baseline", &mut self.first),
            ("B · Target", &mut self.second),
        ] {
            ui.horizontal_wrapped(|ui| {
                ui.label(tag);
                ComboBox::from_id_salt(tag)
                    .width(300.)
                    .selected_text(title(&boots[*selected]))
                    .show_ui(ui, |ui| {
                        for (i, b) in boots.iter().enumerate().rev() {
                            ui.selectable_value(selected, i, title(b));
                        }
                    });
                if ui.button("Inspect").clicked() {
                    self.detail = Some(Detail::Boot(*selected));
                }
            });
        }
        ui.horizontal_wrapped(|ui| {
            if ui.button("Swap").clicked() {
                std::mem::swap(&mut self.first, &mut self.second);
            }
            if ui.button("Last two").clicked() {
                self.first = boots.len() - 2;
                self.second = boots.len() - 1;
            }
            ui.checkbox(&mut self.changed_only, "Only changed timings");
        });
        if self.first == self.second {
            ui.colored_label(t.warning, "Select two different boots.");
            return;
        }
        let (left, right) = (&boots[self.first], &boots[self.second]);
        metrics(
            ui,
            t,
            &[
                (
                    "Total · B − A",
                    delta(left.ms(TOTAL), right.ms(TOTAL)),
                    "Positive means slower",
                ),
                (
                    "Main path · B − A",
                    delta(left.ms(MAIN), right.ms(MAIN)),
                    "To desktop",
                ),
                (
                    "Post-boot · B − A",
                    delta(left.ms(POST), right.ms(POST)),
                    "Settling time",
                ),
            ],
        );
        ui.label(format!(
            "Startup app count: {} → {}   ·   Post-install: {} → {}",
            number(left.apps),
            number(right.apps),
            yes(left.installed),
            yes(right.installed)
        ));
        ui.collapsing("Compare linked startup delays", |ui| {
            let pairs = a.compare_impact(self.first, self.second);
            if pairs.is_empty() {
                ui.label("No startup observations matched either selected boot.");
                return;
            }
            ui.label(small(t, "Peak extra time per item. Missing events are not zero. Select an item for occurrence counts, versions and match evidence."));
            let range = pages(ui, t, &mut self.page_ids[2], pairs.len(), 8);
            timing_row(ui, t, ["Item", "Peak A", "Peak B", "Change"], true);
            for (index, l, r) in &pairs[range] {
                let g = &a.groups[*index];
                let name = &a.report.impacts[g.hits[0]].name;
                if timing_row(ui, t, [name, &elapsed(l.peak), &elapsed(r.peak), &delta(l.peak, r.peak)], false)
                    .on_hover_text(format!("{} · {name}\nA: {} observations · B: {} observations", g.kind.label(), l.count, r.count)).clicked() {
                    self.detail = Some(Detail::Group(*index));
                    self.detail_page = 0;
                }
            }
        });
        ui.label(small(t, "Windows timings can overlap; never sum the subphases. Compare similar sign-ins and update states. Hover a row for original millisecond precision."));
        timing_row(ui, t, ["Timing", "Baseline A", "Target B", "Change"], true);
        let mut count = 0;
        for (i, &(key, label)) in PHASES.iter().enumerate() {
            let (l, r) = (left.ms(key), right.ms(key));
            if (l.is_none() && r.is_none()) || (self.changed_only && l == r) {
                continue;
            }
            count += 1;
            if timing_row(
                ui,
                t,
                [label, &elapsed(l), &elapsed(r), &delta(l, r)],
                false,
            )
            .on_hover_text(format!("{key}   ·   {} → {} ms", number(l), number(r)))
            .clicked()
            {
                self.detail = Some(Detail::Timing(i));
            }
        }
        if count == 0 {
            ui.label("No matching timing differences.");
        }
    }

    fn impact(&mut self, ui: &mut Ui, t: Palette, a: &Analysis) {
        if a.groups.is_empty() {
            empty(
                ui,
                t,
                "\u{e945}",
                "No startup delays reported",
                "Windows may not emit events 101–103 on every boot. An empty list does not prove that every startup app was fast.",
            );
            return;
        }
        ui.horizontal_wrapped(|ui| {
            for (i, label) in ["All", "Apps", "Drivers", "Services"].iter().enumerate() {
                if ui
                    .selectable_value(&mut self.group_filter, i, *label)
                    .changed()
                {
                    self.page_ids[1] = 0;
                }
            }
            if ui.checkbox(&mut self.recurring, "Multiple boots").changed() {
                self.page_ids[1] = 0;
            }
        });
        ui.horizontal_wrapped(|ui| {
            if pulse_ui::search(ui, &mut self.group_q, "Name or publisher · Ctrl+F", 245.).changed()
            {
                self.page_ids[1] = 0;
            }
            if ui.checkbox(&mut self.frequency, "Frequent first").changed() {
                self.page_ids[1] = 0;
            }
            if ui.button("Clear").clicked() {
                self.group_q.clear();
                self.group_filter = 0;
                self.recurring = false;
                self.page_ids[1] = 0;
            }
        });
        let q = self.group_q.trim().to_lowercase();
        let mut matches: Vec<_> = a
            .groups
            .iter()
            .enumerate()
            .filter(|(_, g)| {
                let filter = self.group_filter == 0
                    || g.kind == [Kind::App, Kind::Driver, Kind::Service][self.group_filter - 1];
                filter && (!self.recurring || g.linked > 1) && g.search.contains(&q)
            })
            .collect();
        if self.frequency {
            matches.sort_by_key(|(_, g)| Reverse((g.linked, g.hits.len())));
        }
        ui.label(small(t, "Peak extra is Windows’ largest reported degradation, not reclaimable time. Events can overlap. Grouped by type and name. Select a row to check matches and versions."));
        if matches.is_empty() {
            empty(
                ui,
                t,
                "\u{e721}",
                "No matching observations",
                "Clear the filters to review all startup events.",
            );
            return;
        }
        let range = pages(ui, t, &mut self.page_ids[1], matches.len(), 10);
        for &(i, g) in &matches[range] {
            let latest = &a.report.impacts[g.hits[0]];
            let title = format!(
                "{}    ·    {}    ·    Peak extra {}",
                latest.name,
                g.kind.label(),
                elapsed(g.peak)
            );
            let sub = format!(
                "{} observations  ·  {} linked boots  ·  Median extra {}  ·  {}",
                g.hits.len(),
                g.linked,
                seconds(g.typical),
                latest.friendly
            );
            if pulse_ui::item(ui, t, &title, &sub, false)
                .on_hover_text(&title)
                .clicked()
            {
                self.detail = Some(Detail::Group(i));
            }
        }
    }

    pub fn inspect(&mut self, ctx: &Context, t: Palette, a: &Analysis) {
        let Some(detail) = &self.detail else {
            self.detail_page = 0;
            return;
        };
        let mut next = None;
        let mut compare = None;
        let m = Modal::new("boot-detail".into()).frame(pulse_ui::card(t)).show(ctx, |ui| {
            ui.set_width(570.);
            ScrollArea::vertical().id_salt("detail-content").max_height(ctx.content_rect().height() - 155.).show(ui, |ui| {
                match *detail {
                    Detail::Boot(i) => {
                        let b = &a.report.boots[i];
                        ui.label(section(title(b)));
                        ui.label(small(t, format!("Event 100 · {} UTC · Boot {} · Record {}", if b.logged_only { "Log time" } else { "Start" }, number(b.instance), b.record.map(|r| r.to_string()).unwrap_or_else(|| "—".into()))));
                        ui.horizontal_wrapped(|ui| {
                            if ui.button("Set as baseline A").clicked() { compare = Some((true, i)); }
                            if ui.button("Compare as target B").clicked() { compare = Some((false, i)); }
                        });
                        property(ui, t, "Startup apps", &number(b.apps));
                        property(ui, t, "Post-install", yes(b.installed));
                        property(ui, t, "Degradation", yes(b.degraded));
                        ui.label(section("Linked delays"));
                        let linked: Vec<_> = a.links.iter().enumerate().filter_map(|(j, link)| link.filter(|x| x.index == i).map(|x| (j, x))).collect();
                        if linked.is_empty() { ui.label(small(t, "No matching impact events.")); }
                        let range = pages(ui, t, &mut self.detail_page, linked.len(), 6);
                        for &(j, link) in &linked[range] {
                            let h = &a.report.impacts[j];
                            if pulse_ui::item(ui, t, &format!("{} · extra {}", h.name, elapsed(h.extra)), link.evidence, false).clicked()
                                && let Some(index) = a.groups.iter().position(|g| g.hits.contains(&j)) {
                                next = Some(Detail::Group(index));
                            }
                        }
                        ui.label(section("Windows timings"));
                        ui.label(small(t, "Bars compare recorded durations with the largest timing. Subphases may overlap."));
                        let max = b.phases.values().copied().max().unwrap_or(1).max(1);
                        for &(key, name) in PHASES {
                            if let Some(ms) = b.ms(key) {
                                ui.label(format!("{name}   ·   {ms} ms")).on_hover_text(key);
                                pulse_ui::meter(ui, t, ms as f32 / max as f32, if key == POST { t.series[1] } else { t.accent });
                            }
                        }
                    }
                    Detail::Group(i) => {
                        let g = &a.groups[i];
                        let last = &a.report.impacts[g.hits[0]];
                        ui.label(section(&last.name));
                        ui.label(format!("{} · Event {} · {} observations · {} distinct linked boots", g.kind.label(), g.kind.event(), g.hits.len(), g.linked));
                        ui.label(small(t, "Total = Windows start duration. Extra = reported degradation, not a portion to add to the total. Unlinked observations still count toward peak and median."));
                        let range = pages(ui, t, &mut self.detail_page, g.hits.len(), 6);
                        for &j in &g.hits[range] {
                            let h = &a.report.impacts[j];
                            ui.separator();
                            ui.strong(format!("{} UTC  ·  {}", date(h.at), if h.logged_only { "Log time" } else { "Incident" }));
                            ui.label(format!("Total {} ms    ·    Extra {} ms    ·    Record {}", number(h.total), number(h.extra), h.record.map(|n| n.to_string()).unwrap_or_else(|| "—".into())));
                            for s in [&h.friendly, &h.company, &h.version] { if !s.is_empty() { ui.label(small(t, s)); } }
                            if let Some(link) = a.links[j] {
                                if ui.button(format!("Inspect boot · {}", date(a.report.boots[link.index].at))).clicked() { next = Some(Detail::Boot(link.index)); }
                                ui.label(small(t, link.evidence));
                            } else { ui.label(small(t, "No unique matching boot.")); }
                        }
                    }
                    Detail::Timing(i) => {
                        let (key, label) = PHASES[i];
                        ui.label(section(label));
                        ui.label(small(t, format!("Event 100 · {key}")));
                        let left = a.report.boots[self.first].ms(key);
                        let right = a.report.boots[self.second].ms(key);
                        property(ui, t, "Baseline A", &format!("{} ms", number(left)));
                        property(ui, t, "Target B", &format!("{} ms", number(right)));
                        if let Some((l, r)) = left.zip(right) {
                            property(ui, t, "Change B − A", &format!("{:+} ms", i64::from(r) - i64::from(l)));
                            if l > 0 {
                                property(ui, t, "Relative change", &format!("{:+.1}%", 100. * (f64::from(r) / f64::from(l) - 1.)));
                            }
                        } else { ui.label("One boot is missing this timing. A difference cannot be calculated."); }
                        ui.label(small(t, "Positive changes mean longer durations. Timings may overlap; this is not the time saved by disabling an item."));
                    }
                }
            });
            ui.button("Close   ·   Esc").clicked()
        });
        if let Some((baseline, i)) = compare {
            if baseline {
                self.first = i;
                self.page = 1;
            } else {
                self.second = i;
                self.page = 2;
            }
            self.detail = None;
        } else if next.is_some() {
            self.detail_page = 0;
            self.detail = next;
        } else if m.inner || m.should_close() {
            self.detail = None;
        }
    }
}

pub fn guide(ui: &mut Ui, t: Palette, a: Option<&Analysis>) {
    if let Some(a) = a {
        panel(ui, t, |ui| {
            ui.label(section("Report coverage"));
            if let Some(captured) = a.report.captured {
                ui.label(format!("Captured {} UTC", date(captured)));
            }
            ui.label(format!("{} boots  ·  {} unlinked impacts  ·  {} unsupported, duplicate or incomplete XML records skipped", a.report.boots.len(), a.links.iter().filter(|v| v.is_none()).count(), a.report.skipped));
            if a.report.at_limit {
                ui.colored_label(
                    t.warning,
                    "Reached the 1,500-event capture limit. Earlier records may be missing.",
                );
            }
        });
    }
    for (title, text) in [
        (
            "Read Windows measurements",
            "Read this PC queries the latest 1,500 events 100–103 from Diagnostics-Performance / Operational. Open accepts a Boot JSON export or Windows event XML for one PC, not EVTX. Exports include names and times but not full executable paths or computer names.",
        ),
        (
            "Compare like with like",
            "Total, main path and post-boot are separate event 100 measurements. Settling includes activity after sign-in. Subphase timings overlap. Firmware is outside this measurement. Post-install and Fast Startup can change results.",
        ),
        (
            "Investigate delays",
            "Windows may flag apps (101), drivers (102) or services (103). Matching uses a unique activity ID, incident near boot start, then a unique recorded boot window. Log time alone is not proof. No event does not mean zero delay.",
        ),
        (
            "Shortcuts",
            "F5 or Ctrl+R read this PC · Ctrl+O open · Ctrl+E export JSON · Ctrl+1–5 navigate · Ctrl+F search History or Startup impact · Tab / Enter select · Esc close · Ctrl+B sidebar",
        ),
    ] {
        panel(ui, t, |ui| {
            ui.label(section(title));
            ui.label(text);
        });
    }
}
