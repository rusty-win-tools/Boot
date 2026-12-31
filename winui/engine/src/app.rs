use anyhow::{Context, Result, bail, ensure};
use rusty_boot_engine::{
    desk,
    model::{self, Analysis, MAIN, PHASES, POST, TOTAL, median},
};
use serde_json::{Value, json};
use std::{
    os::windows::fs::MetadataExt,
    path::{Component, Path},
    sync::Arc,
    thread::{self, JoinHandle},
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_REPARSE_POINT, GetDriveTypeW,
};

#[derive(Default)]
pub struct Engine {
    data: Option<Analysis>,
    scan: Option<Scan>,
}

struct Scan {
    work: Arc<desk::Work>,
    worker: JoinHandle<Result<model::Report>>,
}

impl Drop for Engine {
    fn drop(&mut self) {
        if let Some(scan) = self.scan.take() {
            scan.work.cancel();
            let _ = scan.worker.join();
        }
    }
}

fn input(request: &Value) -> Result<&Path> {
    let path = match request.get("inputs") {
        None => &request["path"],
        Some(Value::Array(items)) if items.len() == 1 && request["path"].is_null() => &items[0],
        _ => bail!("Choose exactly one Boot XML or JSON report."),
    };
    Ok(Path::new(
        path.as_str().context("Choose a local report file.")?,
    ))
}

fn open(file: &Path) -> Result<model::Report> {
    let mut current = file
        .ancestors()
        .last()
        .context("Choose a local file.")?
        .to_owned();
    for part in file.components().skip(2) {
        let Component::Normal(name) = part else {
            bail!("Choose a direct path to a local file.")
        };
        current.push(name);
        let info = std::fs::symlink_metadata(&current)?;
        ensure!(
            info.file_attributes() & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_REPARSE_POINT) == 0,
            "Copy this report out of links or offline folders first."
        );
    }
    let body = desk::read(file)?;
    let json = file
        .extension()
        .is_some_and(|e| e.eq_ignore_ascii_case("json"));
    ensure!(
        body.trim_start().starts_with(if json { '{' } else { '<' }),
        "The report contents do not match the extension."
    );
    model::parse(&body)
}

fn summary(a: &Analysis) -> Value {
    let report = &a.report;
    let mut linked = vec![0; report.boots.len()];
    for link in a.links.iter().flatten() {
        linked[link.index] += 1;
    }
    let recent = report
        .boots
        .iter()
        .rev()
        .skip(1)
        .take(5)
        .filter_map(|b| b.ms(TOTAL));
    let typical = median(recent.clone());
    let delta = report
        .boots
        .last()
        .and_then(|b| b.ms(TOTAL))
        .zip(typical)
        .map(|(ms, prior)| f64::from(ms) - prior);
    let boots = report.boots.iter().enumerate().map(|(i,b)| json!({
        "id":i, "time":b.at.format("%Y-%m-%d %H:%M:%S").to_string(), "logged":b.logged_only,
        "number":b.instance, "apps":b.apps, "flagged":b.degraded, "installed":b.installed,"activity":b.activity,
        "total":b.ms(TOTAL), "main":b.ms(MAIN), "post":b.ms(POST), "linked":linked[i], "record":b.record
    })).collect::<Vec<_>>();
    let groups = a
        .groups
        .iter()
        .enumerate()
        .map(|(i, g)| {
            let latest = &report.impacts[g.hits[0]];
            json!({
                "id":i, "name":latest.name, "kind":g.kind.label(), "event":g.kind.event(),
                "publisher":latest.company, "friendly":latest.friendly,
                "count":g.hits.len(), "linked":g.linked, "peak":g.peak, "median":g.typical
            })
        })
        .collect::<Vec<_>>();
    json!({
        "boots":boots, "groups":groups, "prior":typical, "change":delta, "measured":recent.count(),
        "captured":report.captured.map(|t|t.format("%Y-%m-%d %H:%M:%S").to_string()),
        "skipped":report.skipped, "limited":report.at_limit, "impacts":report.impacts.len(),
        "unlinked":a.links.iter().filter(|link| link.is_none()).count()
    })
}

fn observation(a: &Analysis, i: usize) -> Value {
    let entry = &a.report.impacts[i];
    let link = a.links[i];
    json!({
        "name":entry.name, "time":entry.at.format("%Y-%m-%d %H:%M:%S").to_string(), "logged":entry.logged_only,
        "publisher":entry.company, "version":entry.version, "record":entry.record, "activity":entry.activity,
        "friendly":entry.friendly,"event":entry.kind.event(),
        "total":entry.total, "extra":entry.extra, "boot":link.map(|l| l.index), "evidence":link.map(|l| l.evidence)
    })
}

fn boot(a: &Analysis, id: usize) -> Result<Value> {
    let boot = a
        .report
        .boots
        .get(id)
        .context("Choose a recorded startup.")?;
    let phases = PHASES
        .iter()
        .filter_map(|(key, label)| boot.ms(key).map(|ms| json!({"name":label,"ms":ms})))
        .collect::<Vec<_>>();
    let observations = a
        .links
        .iter()
        .enumerate()
        .rev()
        .filter_map(|(i, link)| link.filter(|l| l.index == id).map(|_| observation(a, i)))
        .collect::<Vec<_>>();
    Ok(json!({"phases":phases,"observations":observations}))
}

fn comparison(label: &str, left: Option<u32>, right: Option<u32>) -> Value {
    let diff = left.zip(right).map(|(a, b)| i64::from(b) - i64::from(a));
    let percent = diff
        .zip(left.filter(|n| *n > 0))
        .map(|(d, n)| 100. * d as f64 / f64::from(n));
    json!({"label":label,"a":left,"b":right,"delta":diff,"percent":percent})
}

fn compare(a: &Analysis, first: usize, second: usize) -> Result<Value> {
    ensure!(first != second, "Choose two different startups.");
    let left = a
        .report
        .boots
        .get(first)
        .context("Choose a baseline startup.")?;
    let right = a
        .report
        .boots
        .get(second)
        .context("Choose a target startup.")?;
    let phases = PHASES
        .iter()
        .filter(|(key, _)| left.ms(key).is_some() || right.ms(key).is_some())
        .map(|(key, label)| {
            let mut row = comparison(label, left.ms(key), right.ms(key));
            row["field"] = json!(key);
            row
        })
        .collect::<Vec<_>>();
    let items = a
        .compare_impact(first, second)
        .into_iter()
        .map(|(id, l, r)| {
            let group = &a.groups[id];
            let item = &a.report.impacts[group.hits[0]];
            let mut row = comparison(
                &format!("{}  ·  {}", item.name, group.kind.label()),
                l.peak,
                r.peak,
            );
            row["counts"] = json!([l.count, r.count]);
            row["group"] = json!(id);
            row
        })
        .collect::<Vec<_>>();
    Ok(json!({"phases":phases,"items":items}))
}

impl Engine {
    fn replace(&mut self, report: model::Report) -> Value {
        let data = Analysis::new(report);
        let result = summary(&data);
        self.data = Some(data);
        result
    }

    fn finish_scan(&mut self) -> Result<Value> {
        let scan = self.scan.take().context("No read is running.")?;
        let report = scan
            .worker
            .join()
            .map_err(|_| anyhow::anyhow!("The event query stopped unexpectedly."))?;
        if scan.work.cancelled() {
            return Ok(json!({"cancelled":true}));
        }
        Ok(self.replace(report?))
    }

    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        let op = request["op"].as_str().context("Select a Boot operation.")?;
        match op {
            "cancel" => {
                if let Some(scan) = &self.scan {
                    scan.work.cancel();
                }
                return Ok(json!(self.scan.is_some()));
            }
            "progress" => {
                let scan = self.scan.as_ref().context("No read is running.")?;
                if !scan.worker.is_finished() {
                    return Ok(json!({"phase":scan.work.phase()}));
                }
                return self.finish_scan();
            }
            "read" | "open" | "export" if self.scan.is_some() => {
                bail!("Wait for the read or cancel it first.")
            }
            "read" => {
                let work = Arc::new(desk::Work::default());
                let token = Arc::clone(&work);
                let worker = thread::Builder::new()
                    .name("Boot timing query".into())
                    .spawn(move || model::collect(&token))?;
                self.scan = Some(Scan { work, worker });
                return Ok(json!({"phase":"Starting event query…"}));
            }
            _ => {}
        }
        let path = || -> Result<&Path> {
            let file = if op == "open" {
                input(request)?
            } else {
                Path::new(request["path"].as_str().context("Choose a file.")?)
            };
            ensure!(crate::store::local(file), "Choose a file on a local drive.");
            let root = [
                file.as_os_str().as_encoded_bytes()[0] as u16,
                b':' as u16,
                b'\\' as u16,
                0,
            ];
            ensure!(
                matches!(unsafe { GetDriveTypeW(root.as_ptr()) }, 2 | 3 | 5 | 6),
                "Choose a local file, not a network location."
            );
            ensure!(
                op != "open"
                    || file.extension().is_some_and(
                        |e| e.eq_ignore_ascii_case("xml") || e.eq_ignore_ascii_case("json")
                    ),
                "Choose an event XML document or Boot JSON file."
            );
            Ok(file)
        };
        let id = |key: &str| {
            request[key]
                .as_u64()
                .map(|i| i as usize)
                .context("Select a record.")
        };
        if op == "open" {
            return Ok(self.replace(open(path()?)?));
        }
        let a = self
            .data
            .as_ref()
            .context("Read this PC or open a saved report first.")?;
        match op {
            "boot" => boot(a, id("id")?),
            "impact" => {
                let group = a
                    .groups
                    .get(id("id")?)
                    .context("Select a startup observation.")?;
                Ok(Value::Array(
                    group.hits.iter().map(|&i| observation(a, i)).collect(),
                ))
            }
            "compare" => compare(a, id("first")?, id("second")?),
            "export" => {
                let (extension, bytes) = match request["format"].as_str() {
                    Some("json") => ("json", serde_json::to_vec_pretty(&a.report)?),
                    Some("csv") => {
                        ensure!(
                            !a.report.boots.is_empty(),
                            "No boot timings are available to export."
                        );
                        ("csv", model::timings_csv(&a.report).into_bytes())
                    }
                    _ => bail!("Choose JSON or CSV."),
                };
                desk::save(path()?, extension, &bytes, request["replace"] == true)?;
                Ok(json!(true))
            }
            _ => bail!("Unknown Boot operation"),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fixture() -> Analysis {
        let mut events = String::new();
        for (index, total) in [90000, 10000, 11000, 12000, 13000, 14000, 15000]
            .iter()
            .enumerate()
        {
            events.push_str(&format!(r#"<Event><System><Provider Name="Microsoft-Windows-Diagnostics-Performance"/>
                <EventID>100</EventID><TimeCreated SystemTime="2026-02-07T00:0{index}:00Z"/></System>
                <EventData><Data Name="BootTime">{total}</Data></EventData></Event>"#));
        }
        Analysis::new(model::parse(&events).unwrap())
    }

    #[test]
    fn rejected_handoffs_leave_existing_comparisons_available() -> Result<()> {
        let mut engine = Engine {
            data: Some(fixture()),
            scan: None,
        };
        for inputs in [
            json!([]),
            json!(["C:\\a.xml", "C:\\b.xml"]),
            json!(["\\\\other\\report.xml"]),
            json!(["C:\\event.evtx"]),
        ] {
            assert!(
                engine
                    .handle(&json!({"op":"open","inputs":inputs}))
                    .is_err()
            );
        }
        assert_eq!(
            engine.handle(&json!({"op":"compare","first":1,"second":6}))?["phases"][0]["delta"],
            5000
        );
        Ok(())
    }

    #[test]
    fn cancelled_read_keeps_selected_boot_comparisons_available() -> Result<()> {
        let work = Arc::new(desk::Work::default());
        let worker = thread::spawn(|| {
            let mut report = fixture().report;
            report.boots.truncate(1);
            Ok(report)
        });
        let mut engine = Engine {
            data: Some(fixture()),
            scan: Some(Scan { work, worker }),
        };
        assert_eq!(engine.handle(&json!({"op":"cancel"}))?, true);
        assert_eq!(engine.finish_scan()?["cancelled"], true);
        assert_eq!(
            engine.handle(&json!({"op":"compare","first":1,"second":6}))?["phases"][0]["delta"],
            5000
        );
        Ok(())
    }

    #[test]
    fn previous_five_exclude_the_latest_and_older_outliers() {
        let report = summary(&fixture());
        assert_eq!(report["prior"], 12000.);
        assert_eq!(report["change"], 3000.);
        assert!(report["boots"][6]["post"].is_null());
    }

    #[test]
    fn comparison_preserves_missing_and_zero_timings_and_uses_target_minus_baseline() {
        let data = fixture();
        assert!(compare(&data, 1, 1).is_err());
        assert!(compare(&data, 0, 10).is_err());
        assert_eq!(compare(&data, 6, 1).unwrap()["phases"][0]["delta"], -5000);
        assert!(comparison("Timing", None, Some(25))["delta"].is_null());
        assert!(comparison("Timing", Some(0), Some(25))["percent"].is_null());
    }
}
