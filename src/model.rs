use crate::{
    desk::{Work, decode},
    events::{self, Event, Time},
};
use anyhow::{Context, Result, ensure};
use chrono::Utc;
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

const FORMAT: &str = "rusty.boot/1";
const CHANNEL: &str = "Microsoft-Windows-Diagnostics-Performance/Operational";
const FILTER: &str = "/q:*[System[Provider[@Name='Microsoft-Windows-Diagnostics-Performance'] and (EventID=100 or EventID=101 or EventID=102 or EventID=103)]]";
pub const TOTAL: &str = "BootTime";
pub const MAIN: &str = "MainPathBootTime";
pub const POST: &str = "BootPostBootTime";

pub const PHASES: &[(&str, &str)] = &[
    (TOTAL, "Total recorded boot"),
    (MAIN, "Main path · to desktop"),
    (POST, "Post-boot · settling"),
    ("OSLoaderDuration", "OS loader"),
    ("BootKernelInitTime", "Kernel initialization"),
    ("BootDriverInitTime", "Driver initialization"),
    ("BootDevicesInitTime", "Device initialization"),
    ("BootPNPInitDuration", "Boot Plug and Play"),
    ("SystemPNPInitDuration", "System Plug and Play"),
    ("BootPrefetchInitTime", "Prefetch"),
    ("BootAutoChkTime", "Disk check"),
    ("BootSmssInitTime", "Session manager"),
    ("BootCriticalServicesInitTime", "Critical services"),
    ("Session0InitDuration", "System session"),
    ("Session1InitDuration", "User session"),
    ("SessionInitOtherDuration", "Other session work"),
    ("BootMachineProfileProcessingTime", "Machine profile"),
    ("BootUserProfileProcessingTime", "User profile"),
    ("OtherLogonInitActivityDuration", "Other logon work"),
    ("UserLogonWaitDuration", "User logon wait"),
    ("BootExplorerInitTime", "Explorer initialization"),
];

#[derive(Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Report {
    format: String,
    pub captured: Option<Time>,
    pub skipped: u32,
    pub at_limit: bool,
    pub boots: Vec<Boot>,
    pub impacts: Vec<Impact>,
}

#[derive(Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Boot {
    pub at: Time,
    pub logged_only: bool,
    pub record: Option<u64>,
    pub activity: Option<String>,
    pub instance: Option<u32>,
    pub apps: Option<u32>,
    pub degraded: Option<bool>,
    pub installed: Option<bool>,
    pub phases: BTreeMap<String, u32>,
}

impl Boot {
    pub fn ms(&self, key: &str) -> Option<u32> {
        self.phases.get(key).copied()
    }

    fn from_event(e: Event) -> Option<Self> {
        let start = e.time("BootStartTime");
        let phases: BTreeMap<_, _> = PHASES
            .iter()
            .filter_map(|&(id, _)| Some((id.to_owned(), e.number(id)?)))
            .collect();
        if phases.is_empty() {
            return None;
        }
        let flag = |name| match e.field(name)?.to_ascii_lowercase().as_str() {
            "true" | "1" => Some(true),
            "false" | "0" => Some(false),
            _ => None,
        };
        Some(Self {
            at: start.or(e.created)?,
            logged_only: start.is_none(),
            record: e.record,
            instance: e.number("SystemBootInstance"),
            apps: e.number("BootNumStartupApps"),
            degraded: flag("BootIsDegradation"),
            installed: flag("BootIsRebootAfterInstall"),
            activity: e.activity,
            phases,
        })
    }
}

#[derive(Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Debug, Serialize, Deserialize)]
pub enum Kind {
    App,
    Driver,
    Service,
}

impl Kind {
    pub fn label(self) -> &'static str {
        match self {
            Self::App => "App",
            Self::Driver => "Driver",
            Self::Service => "Service",
        }
    }
    pub fn event(self) -> u16 {
        match self {
            Self::App => 101,
            Self::Driver => 102,
            Self::Service => 103,
        }
    }
}

#[derive(Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Impact {
    pub kind: Kind,
    pub at: Time,
    pub logged_only: bool,
    pub activity: Option<String>,
    pub record: Option<u64>,
    pub name: String,
    pub friendly: String,
    pub company: String,
    pub version: String,
    pub total: Option<u32>,
    pub extra: Option<u32>,
}

impl Impact {
    fn from_event(e: Event) -> Option<Self> {
        let kind = match e.id {
            101 => Kind::App,
            102 => Kind::Driver,
            103 => Kind::Service,
            _ => return None,
        };
        let start = e.time("StartTime").or_else(|| e.time("IncidentTime"));
        let name = e
            .field("Name")
            .or_else(|| e.field("ServiceName"))
            .or_else(|| e.field("FriendlyName"))?;
        let name = name.rsplit(['\\', '/']).next()?.trim().to_owned();
        if name.is_empty() {
            return None;
        }
        Some(Self {
            kind,
            at: start.or(e.created)?,
            logged_only: start.is_none(),
            record: e.record,
            name,
            friendly: e.field("FriendlyName").unwrap_or_default().to_owned(),
            version: e.field("Version").unwrap_or_default().to_owned(),
            company: e.field("CompanyName").unwrap_or_default().to_owned(),
            total: e.number("TotalTime"),
            extra: e.number("DegradationTime"),
            activity: e.activity,
        })
    }
}

fn xml(text: &str) -> Result<Report> {
    let mut fields: Vec<_> = PHASES.iter().map(|p| p.0).collect();
    fields.extend([
        "BootStartTime",
        "SystemBootInstance",
        "BootNumStartupApps",
        "BootIsDegradation",
        "BootIsRebootAfterInstall",
        "StartTime",
        "IncidentTime",
        "Name",
        "ServiceName",
        "FriendlyName",
        "Version",
        "CompanyName",
        "TotalTime",
        "DegradationTime",
    ]);
    let events = events::parse(
        text,
        |p, id| p == "Microsoft-Windows-Diagnostics-Performance" && (100..=103).contains(&id),
        &fields,
    )?;
    let mut r = Report {
        format: FORMAT.to_owned(),
        captured: None,
        skipped: events.skipped,
        at_limit: false,
        boots: vec![],
        impacts: vec![],
    };
    for e in events.items {
        if e.id == 100 {
            if let Some(b) = Boot::from_event(e) {
                r.boots.push(b);
            } else {
                r.skipped += 1;
            }
        } else if let Some(i) = Impact::from_event(e) {
            r.impacts.push(i);
        } else {
            r.skipped += 1;
        }
    }
    Ok(r)
}

pub fn parse(input: &str) -> Result<Report> {
    let text = input.trim();
    let mut report: Report = if text.starts_with('{') {
        serde_json::from_str(text).context("Invalid Boot JSON")?
    } else {
        xml(text)?
    };
    ensure!(report.format == FORMAT, "Unsupported Boot file version.");
    ensure!(
        !report.boots.is_empty() || !report.impacts.is_empty(),
        "No usable Diagnostics-Performance events 100–103. Windows may not retain this channel. Try importing an earlier XML or JSON report."
    );
    ensure!(
        report.boots.len() + report.impacts.len() <= 5000,
        "Too many events (5,000 maximum)."
    );
    ensure!(
        report.boots.iter().all(|b| !b.phases.is_empty()
            && b.phases.keys().all(|k| PHASES.iter().any(|p| p.0 == k))
            && b.activity.as_ref().is_none_or(|s| s.len() <= 64)),
        "Unsupported boot timing in report."
    );
    ensure!(
        report.impacts.iter().all(|i| !i.name.is_empty()
            && [&i.name, &i.friendly, &i.company, &i.version]
                .iter()
                .all(|s| s.len() <= 2048)
            && i.activity.as_ref().is_none_or(|s| s.len() <= 64)),
        "Invalid impact record."
    );
    report.boots.sort_by_key(|b| b.at);
    report.impacts.sort_by_key(|i| i.at);
    Ok(report)
}

pub fn collect(work: &Work) -> Result<Report> {
    let bytes = work.command("wevtutil.exe", &["qe", CHANNEL, FILTER, "/rd:true", "/c:1500", "/f:xml", "/e:Events", "/uni:true"], None, 40)
        .context("Cannot read Diagnostics-Performance / Operational. Check channel availability or open a saved report.")?;
    work.step("Matching startup observations…")?;
    let mut report = parse(&decode(&bytes)?)?;
    report.captured = Some(Utc::now());
    report.at_limit = report.boots.len() + report.impacts.len() + report.skipped as usize >= 1500;
    Ok(report)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Link {
    pub index: usize,
    pub evidence: &'static str,
}

fn link(boots: &[Boot], impact: &Impact) -> Option<Link> {
    let unique = |matches: &dyn Fn(&Boot) -> bool| {
        let mut found = boots.iter().enumerate().filter(|(_, b)| matches(b));
        let (i, _) = found.next()?;
        found.next().is_none().then_some(i)
    };
    if let Some(id) = &impact.activity
        && let Some(index) = unique(&|b| b.activity.as_ref() == Some(id))
    {
        return Some(Link {
            index,
            evidence: "Same event activity ID",
        });
    }
    if impact.logged_only {
        return None;
    }
    if let Some(index) =
        unique(&|b| !b.logged_only && (impact.at - b.at).num_milliseconds().abs() <= 2000)
    {
        return Some(Link {
            index,
            evidence: "Incident and boot start within 2 s",
        });
    }
    let index = unique(&|b| {
        let delta = (impact.at - b.at).num_milliseconds();
        !b.logged_only
            && delta >= 0
            && b.ms(TOTAL)
                .is_some_and(|ms| delta <= i64::from(ms.min(1_800_000)))
    })?;
    Some(Link {
        index,
        evidence: "Incident within one boot window · estimate",
    })
}

pub fn median(values: impl Iterator<Item = u32>) -> Option<f64> {
    let mut values: Vec<_> = values.collect();
    if values.is_empty() {
        return None;
    }
    values.sort_unstable();
    let n = values.len();
    Some((f64::from(values[(n - 1) / 2]) + f64::from(values[n / 2])) / 2.)
}

pub struct Group {
    pub kind: Kind,
    pub hits: Vec<usize>,
    pub linked: usize,
    pub peak: Option<u32>,
    pub typical: Option<f64>,
    pub search: String,
}

pub struct Analysis {
    pub report: Report,
    pub links: Vec<Option<Link>>,
    pub groups: Vec<Group>,
}

#[derive(Default)]
pub struct Observation {
    pub count: usize,
    pub peak: Option<u32>,
}

impl Analysis {
    pub fn compare_impact(
        &self,
        first: usize,
        second: usize,
    ) -> Vec<(usize, Observation, Observation)> {
        self.groups
            .iter()
            .enumerate()
            .filter_map(|(i, g)| {
                let mut a = Observation::default();
                let mut b = Observation::default();
                for &j in &g.hits {
                    let Some(link) = self.links[j] else { continue };
                    let target = if link.index == first {
                        &mut a
                    } else if link.index == second {
                        &mut b
                    } else {
                        continue;
                    };
                    target.count += 1;
                    target.peak = target.peak.max(self.report.impacts[j].extra);
                }
                (a.count + b.count > 0).then_some((i, a, b))
            })
            .collect()
    }

    pub fn new(report: Report) -> Self {
        let links: Vec<_> = report
            .impacts
            .iter()
            .map(|i| link(&report.boots, i))
            .collect();
        let mut groups: BTreeMap<_, Vec<usize>> = BTreeMap::new();
        for (index, i) in report.impacts.iter().enumerate().rev() {
            groups
                .entry((i.kind, i.name.to_lowercase()))
                .or_default()
                .push(index);
        }
        let mut groups: Vec<_> = groups
            .into_iter()
            .map(|((kind, name), hits)| {
                let linked = hits
                    .iter()
                    .filter_map(|&j| links[j].map(|m| m.index))
                    .collect::<BTreeSet<_>>()
                    .len();
                let peak = hits.iter().filter_map(|&j| report.impacts[j].extra).max();
                let typical = median(hits.iter().filter_map(|&j| report.impacts[j].extra));
                let latest = &report.impacts[hits[0]];
                let search =
                    format!("{name} {} {}", latest.friendly, latest.company).to_lowercase();
                Group {
                    kind,
                    linked,
                    hits,
                    peak,
                    typical,
                    search,
                }
            })
            .collect();
        groups.sort_by_key(|g| std::cmp::Reverse((g.peak, g.hits.len())));
        Self {
            report,
            links,
            groups,
        }
    }
}

pub fn timings_csv(report: &Report) -> String {
    let mut csv = String::from("TimeUTC,TimeSource,SystemBootInstance,BootNumStartupApps");
    for &(key, _) in PHASES {
        csv.push_str(&format!(",{key}_ms"));
    }
    csv.push_str("\r\n");
    let cell = |n: Option<u32>| n.map(|n| n.to_string()).unwrap_or_default();
    for b in &report.boots {
        csv.push_str(&format!(
            "{},{},{},{}",
            b.at.to_rfc3339(),
            if b.logged_only { "Logged" } else { "Started" },
            cell(b.instance),
            cell(b.apps)
        ));
        for &(key, _) in PHASES {
            csv.push(',');
            csv.push_str(&cell(b.ms(key)));
        }
        csv.push_str("\r\n");
    }
    csv
}

#[cfg(test)]
mod tests {
    use super::*;

    fn event(id: u16, data: &str, activity: &str) -> String {
        format!(
            r#"<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event"><System>
        <Provider Name="Microsoft-Windows-Diagnostics-Performance"/><EventID>{id}</EventID>
        <TimeCreated SystemTime="2026-02-01T09:06:14.0000000Z"/><Correlation ActivityID="{activity}"/>
        <Computer>PrivatePC</Computer></System><EventData>{data}</EventData></Event>"#
        )
    }

    fn fixture() -> String {
        let first = event(
            100,
            r#"<Data Name="BootStartTime">2026-01-30T07:00:00Z</Data>
            <Data Name="BootTime">45000</Data><Data Name="MainPathBootTime">27000</Data><Data Name="BootPostBootTime">18000</Data>
            <Data Name="BootNumStartupApps">9</Data><Data Name="BootIsDegradation">false</Data>"#,
            "first",
        );
        let last = event(
            100,
            r#"<Data Name="BootStartTime">2026-02-01T09:05:00.000000000Z</Data>
            <Data Name="BootTime">66000</Data><Data Name="BootDriverInitTime">3456</Data>"#,
            "second",
        );
        let app = event(
            101,
            r#"<Data Name="StartTime">2026-02-01T09:05:02Z</Data>
            <Data Name="Name">Tool.exe</Data><Data Name="DegradationTime">7500</Data><Data Name="TotalTime">17800</Data>
            <Data Name="Path">C:\NotForExport\Tool.exe</Data>"#,
            "",
        );
        let service = event(
            103,
            r#"<Data Name="Name">DemoService</Data><Data Name="TotalTime">3210</Data>"#,
            "first",
        );
        let driver = event(
            102,
            r#"<Data Name="Name">demo.sys</Data><Data Name="DegradationTime">210</Data>"#,
            "",
        );
        let old = event(
            101,
            r#"<Data Name="Name">tool.EXE</Data><Data Name="StartTime">2026-01-30T07:00:30Z</Data>
            <Data Name="DegradationTime">1000</Data>"#,
            "",
        );
        format!("<Events>{last}{app}{service}{driver}{first}{old}</Events>")
    }

    #[test]
    fn sorts_boot_times_preserves_absent_phases_and_roundtrips_selected_data() {
        let report = parse(&fixture()).unwrap();
        assert_eq!(report.boots[0].apps, Some(9));
        assert_eq!(report.boots[0].degraded, Some(false));
        assert_eq!(report.boots[1].ms(POST), None);
        assert_eq!(report.boots[1].ms("BootDriverInitTime"), Some(3456));
        let saved = serde_json::to_string(&report).unwrap();
        assert!(!saved.contains("PrivatePC") && !saved.contains("NotForExport"));
        let back = parse(&saved).unwrap();
        assert_eq!(
            median(back.boots.iter().filter_map(|b| b.ms(TOTAL))),
            Some(55500.)
        );
        let csv = timings_csv(&back);
        assert_eq!(csv.lines().count(), 3);
        assert!(csv.contains("45000,27000,18000"));
    }

    #[test]
    fn distinguishes_activity_incident_window_and_log_time_only() {
        let a = Analysis::new(parse(&fixture()).unwrap());
        let compared = a.compare_impact(0, 1);
        assert_eq!(compared.len(), 2);
        assert_eq!(
            (compared[0].1.peak, compared[0].2.peak),
            (Some(1000), Some(7500))
        );
        assert_eq!(
            (compared[1].1.count, compared[1].2.count, compared[1].2.peak),
            (1, 0, None)
        );
        let g = &a.groups[0];
        assert_eq!(
            (g.kind, g.linked, g.peak, g.typical),
            (Kind::App, 2, Some(7500), Some(4250.))
        );
        assert_eq!(a.links[g.hits[0]].unwrap().index, 1);
        assert_eq!(a.links[g.hits[1]].unwrap().index, 0);
        for (i, impact) in a.report.impacts.iter().enumerate() {
            match impact.kind {
                Kind::Service => assert_eq!(a.links[i].unwrap().index, 0),
                Kind::Driver => assert!(a.links[i].is_none()),
                _ => {}
            }
        }
    }

    #[test]
    fn rejects_empty_unknown_channel_and_non_numeric_timings() {
        assert!(parse("<Events/>").is_err());
        assert!(
            parse(&fixture().replace("Microsoft-Windows-Diagnostics-Performance", "Wrong"))
                .is_err()
        );
        assert!(parse(&event(100, r#"<Data Name="BootTime">-1</Data>"#, "")).is_err());
        let mut report = parse(&fixture()).unwrap();
        report.format = "unknown".to_owned();
        assert!(parse(&serde_json::to_string(&report).unwrap()).is_err());
    }
}
