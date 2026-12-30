#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod desk;
mod events;
mod model;
mod plot;
mod views;

use desk::Desk;
use model::Analysis;
use pulse_ui::{Shell, body, eframe, egui::*, header, primary, small};
use std::{path::PathBuf, sync::Arc};

const NAV: &[(&str, &str)] = &[
    ("\u{e9d2}", "Overview"),
    ("\u{e81c}", "History"),
    ("\u{e8ab}", "Compare"),
    ("\u{e945}", "Startup impact"),
    ("\u{e946}", "Guide"),
];

fn main() {
    pulse_ui::run("Boot", |_, shell| BootApp {
        shell,
        worker: Desk::default(),
        data: None,
        source: String::new(),
        view: views::View::default(),
    });
}

struct BootApp {
    shell: Shell,
    worker: Desk<Done>,
    data: Option<Arc<Analysis>>,
    source: String,
    view: views::View,
}

enum Done {
    Loaded(Arc<Analysis>, String),
    Notice(String),
}

impl BootApp {
    fn scan(&mut self, ctx: &Context) {
        self.worker
            .start(ctx, "Reading boot performance events…", |work| {
                let report = model::collect(work)?;
                let a = Analysis::new(report);
                work.check()?;
                Ok(Some(Done::Loaded(Arc::new(a), "This PC".into())))
            });
    }

    fn open(&mut self, ctx: &Context, path: Option<PathBuf>) {
        self.worker
            .start(ctx, "Opening boot history…", move |work| {
                let Some(path) = desk::pick(path, &["xml", "json"]) else {
                    return Ok(None);
                };
                work.step("Checking event records…")?;
                let report = model::parse(&desk::read(&path)?)?;
                work.step("Matching slow starts to boots…")?;
                let a = Analysis::new(report);
                work.check()?;
                Ok(Some(Done::Loaded(
                    Arc::new(a),
                    format!(
                        "Imported · {}",
                        path.file_name().unwrap_or_default().to_string_lossy()
                    ),
                )))
            });
    }

    fn export(&mut self, ctx: &Context, csv: bool) {
        if let Some(a) = self.data.clone() {
            self.worker.start(ctx, "Preparing export…", move |work| {
                let (name, bytes) = if csv {
                    (
                        "Boot-timings.csv",
                        model::timings_csv(&a.report).into_bytes(),
                    )
                } else {
                    ("Boot-report.json", serde_json::to_vec_pretty(&a.report)?)
                };
                Ok(desk::export(work, name, &bytes)?
                    .map(|p| Done::Notice(format!("Saved {}", p.display()))))
            });
        }
    }

    fn settings(&mut self, ctx: &Context) {
        self.worker
            .start(ctx, "Opening Windows Startup Apps…", |work| {
                work.check()?;
                events::settings("ms-settings:startupapps")?;
                Ok(Some(Done::Notice(
                    "Sent Startup Apps to Windows Settings. Boot does not change settings.".into(),
                )))
            });
    }
}

impl eframe::App for BootApp {
    fn update(&mut self, ctx: &Context, _: &mut eframe::Frame) {
        if let Some(done) = self.worker.poll(ctx) {
            match done {
                Done::Loaded(a, source) => {
                    self.view = views::View::new(a.report.boots.len());
                    self.data = Some(a);
                    self.source = source;
                    self.shell.notice("Boot report ready");
                }
                Done::Notice(msg) => self.shell.notice(msg),
            }
        }
        if self.view.detail.is_none() {
            desk::shortcuts(ctx, &mut self.view.page, NAV.len());
            let paths = pulse_ui::dropped(ctx);
            if !paths.is_empty() && (self.worker.busy() || paths.len() != 1) {
                self.shell
                    .notice("Drop a single report after the current task finishes.");
            } else if !self.worker.busy() {
                if let Some(p) = paths.first() {
                    self.open(ctx, Some(p.clone()));
                } else if desk::key(ctx, Key::O) {
                    self.open(ctx, None);
                } else if desk::key(ctx, Key::R) || ctx.input(|i| i.key_pressed(Key::F5)) {
                    self.scan(ctx);
                } else if desk::key(ctx, Key::E) {
                    self.export(ctx, false);
                }
            }
        }
        self.shell.nav(
            ctx,
            &mut self.view.page,
            NAV,
            "F5   Read this PC\nCtrl+O   Open\nCtrl+E   Export JSON\nCtrl+1–5   Views",
        );
        let t = self.shell.t;
        body(t).show(ctx, |ui| {
            header(ui, NAV[self.view.page].1, |ui| {
                ui.add_enabled_ui(!self.worker.busy(), |ui| {
                    if primary(ui, t, "Read this PC").clicked() { self.scan(ctx); }
                    if ui.button("Open…").clicked() { self.open(ctx, None); }
                    ui.add_enabled_ui(self.data.is_some(), |ui| {
                        ui.menu_button("Export", |ui| {
                            if ui.button("Full report · JSON…").clicked() { ui.close(); self.export(ctx, false); }
                            if ui.add_enabled(self.data.as_ref().is_some_and(|a| !a.report.boots.is_empty()), Button::new("All boot timings · CSV…")).clicked() {
                                ui.close(); self.export(ctx, true);
                            }
                        });
                    });
                });
            });
            self.worker.status(ui, t);
            ScrollArea::vertical().id_salt(("boot", self.view.page)).auto_shrink([false, false]).show(ui, |ui| {
                if let Some(a) = &self.data {
                    let caption = format!("{}  ·  {} boots  ·  {} impact events  ·  All times UTC", self.source, a.report.boots.len(), a.report.impacts.len());
                    ui.add(Label::new(small(t, &caption)).truncate()).on_hover_text(caption);
                    self.view.show(ui, t, a);
                } else {
                    if self.view.page != 4 {
                        pulse_ui::panel(ui, t, |ui| {
                            ui.label(pulse_ui::section("Where does startup time go?"));
                            ui.label("Compare measured boots, separate time to desktop from settling time, and inspect the apps, services and drivers Windows flagged.");
                            ui.add_enabled_ui(!self.worker.busy(), |ui| {
                                ui.horizontal_wrapped(|ui| {
                                    if primary(ui, t, "Read boot history").clicked() { self.scan(ctx); }
                                    if ui.button("Open saved report…").clicked() { self.open(ctx, None); }
                                });
                            });
                            ui.label(small(t, "Read-only, on demand. Or drop a Boot JSON or Windows event XML file here."));
                        });
                    }
                    views::guide(ui, t, None);
                }
                if matches!(self.view.page, 0 | 3 | 4) {
                    pulse_ui::panel(ui, t, |ui| {
                        ui.label(pulse_ui::section("Review optional startup apps"));
                        ui.label("On this PC, review one familiar nonessential app at a time, then compare similar restarts. Do not disable security tools, drivers or unfamiliar services.");
                        if ui.add_enabled(!self.worker.busy(), Button::new("Open Windows Startup Apps")).clicked() { self.settings(ctx); }
                        ui.label(small(t, "Opens local Windows Settings even when viewing an imported report. No changes are made by Boot."));
                    });
                }
            });
        });
        if let Some(a) = &self.data {
            self.view.inspect(ctx, t, a);
        }
        self.shell.finish(ctx);
    }
}
