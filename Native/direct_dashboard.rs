#![windows_subsystem = "windows"]

// Use the pinned Dashboard controls without its offline profile, driver registration,
// process management or SteamVR launcher.
#[allow(dead_code)]
#[path = "../dashboard/components/settings_controls/mod.rs"]
mod controls;
#[path = "../dashboard/components/statistics.rs"]
mod statistics;
mod dashboard {
    pub mod components {
        pub use crate::controls::*;
    }
    pub use alvr_gui_common::theme;
    pub use alvr_packets::ServerRequest;
}

use alvr_events::{Event, EventType};
use alvr_packets::{parse_path, PathValuePair, ServerRequest};
use alvr_session::{settings_schema::SchemaNode, Settings};
use controls::{NestingInfo, SettingControl};
use eframe::egui;
use serde_json::{json, Value};
use std::{sync::mpsc, thread, time::Duration};
use tungstenite::{client::IntoClientRequest, Message};

fn settings(name: &str) -> SettingControl {
    let SchemaNode::Section { entries, .. } =
        Settings::schema(alvr_session::session_settings_default())
    else {
        unreachable!()
    };
    let mut schema = entries
        .into_iter()
        .find(|e| e.name == name)
        .unwrap()
        .content;
    if let SchemaNode::Section { entries, .. } = &mut schema {
        if name == "video" {
            entries.retain(|e| {
                matches!(
                    e.name.as_str(),
                    "transcoding_view_resolution" | "preferred_fps" | "bitrate"
                )
            });
        } else {
            entries.retain(|e| e.name == "game_audio");
        }
        for entry in entries {
            entry.flags.remove("steamvr-restart");
            if entry.name == "bitrate" {
                if let SchemaNode::Section { entries, .. } = &mut entry.content {
                    entries.retain(|e| e.name != "image_corruption_fix");
                }
            }
        }
    }
    SettingControl::new(
        NestingInfo {
            path: parse_path(&format!("session_settings.{name}")),
            indentation_level: 0,
        },
        schema,
    )
}

fn microphone_setup(ui: &mut egui::Ui) {
    ui.horizontal_wrapped(|ui| {
        ui.label("First time on this PC? The glasses microphone requires a virtual audio driver.");
        ui.hyperlink_to("Download VB-CABLE", "https://vb-audio.com/Cable/");
    });
    ui.label("Install the Windows driver and restart the PC. Keep your normal speakers as the default output.");
}

struct Dashboard {
    events: mpsc::Receiver<Option<EventType>>,
    requests: mpsc::Sender<ServerRequest>,
    values: Value,
    rate: u32,
    size: (u32, u32),
    adapters: Vec<(u32, String)>,
    tab: usize,
    video: SettingControl,
    audio: SettingControl,
    stats: statistics::StatisticsTab,
    has_stats: bool,
    capture_file: Option<std::path::PathBuf>,
    capture_error: bool,
}

impl Dashboard {
    fn new(ctx: &egui::Context) -> Self {
        alvr_gui_common::theme::set_theme(ctx);
        let (send, events) = mpsc::channel();
        let (requests, receive) = mpsc::channel();
        let ctx = ctx.clone();
        thread::spawn(move || {
            let agent: ureq::Agent = ureq::Agent::config_builder()
                .timeout_global(Some(Duration::from_secs(2)))
                .build()
                .into();
            let post = |request: &ServerRequest| {
                agent
                    .post("http://127.0.0.1:18082/api/dashboard-request")
                    .header("X-ALVR", "true")
                    .send_json(request)
                    .is_ok()
            };
            loop {
                if send.send(None).is_err() {
                    return;
                }
                ctx.request_repaint();
                thread::sleep(Duration::from_millis(350));
                let Ok(socket) = std::net::TcpStream::connect("127.0.0.1:18082") else {
                    continue;
                };
                socket
                    .set_read_timeout(Some(Duration::from_millis(250)))
                    .ok();
                let mut req = "ws://127.0.0.1:18082/api/events"
                    .into_client_request()
                    .unwrap();
                req.headers_mut().insert("X-ALVR", "true".parse().unwrap());
                let Ok((mut ws, _)) = tungstenite::client(req, socket) else {
                    continue;
                };
                ws.get_mut().set_nonblocking(true).ok();
                while receive.try_recv().is_ok() {}
                if !post(&ServerRequest::GetSession) {
                    continue;
                }
                loop {
                    if let Ok(request) = receive.try_recv() {
                        if !post(&request) || !post(&ServerRequest::GetSession) {
                            break;
                        }
                    }
                    match ws.read() {
                        Ok(Message::Text(text)) => {
                            if let Ok(Event {
                                event_type:
                                    event @ (EventType::Session(_)
                                    | EventType::GraphStatistics(_)
                                    | EventType::StatisticsSummary(_)),
                                ..
                            }) = serde_json::from_str(&text)
                            {
                                if send.send(Some(event)).is_err() {
                                    return;
                                }
                                ctx.request_repaint_after(Duration::from_millis(33));
                            }
                        }
                        Err(tungstenite::Error::Io(e))
                            if e.kind() == std::io::ErrorKind::WouldBlock =>
                        {
                            thread::sleep(Duration::from_millis(15))
                        }
                        Ok(Message::Close(_)) | Err(_) => break,
                        _ => (),
                    }
                }
            }
        });
        Self {
            events,
            requests,
            values: Value::Null,
            rate: 0,
            size: (0, 0),
            adapters: std::env::args()
                .skip(1)
                .filter_map(|arg| {
                    let (id, name) = arg.split_once(':')?;
                    Some((id.parse().ok()?, name.to_owned()))
                })
                .collect(),
            tab: 0,
            video: settings("video"),
            audio: settings("audio"),
            stats: statistics::StatisticsTab::new(),
            has_stats: false,
            capture_file: std::env::var_os("LOCALAPPDATA").map(|base| {
                std::path::PathBuf::from(base)
                    .join("AVTL")
                    .join("Direct")
                    .join("capture-all-apps")
            }),
            capture_error: false,
        }
    }
}

impl eframe::App for Dashboard {
    fn update(&mut self, ctx: &egui::Context, _: &mut eframe::Frame) {
        for event in self.events.try_iter() {
            match event {
                None => {
                    self.values = Value::Null;
                    self.rate = 0;
                    self.has_stats = false;
                }
                Some(EventType::Session(s)) => {
                    self.values = json!(s.session_settings);
                    self.size = (
                        s.openvr_config.eye_resolution_width,
                        s.openvr_config.eye_resolution_height,
                    );
                    let rate = if s
                        .client_connections
                        .values()
                        .any(|c| json!(c.connection_state) == "Streaming")
                    {
                        s.openvr_config.refresh_rate as u32
                    } else {
                        0
                    };
                    if rate != self.rate {
                        self.stats = statistics::StatisticsTab::new();
                        self.has_stats = false;
                        self.rate = rate;
                    }
                }
                Some(EventType::GraphStatistics(g)) => self.stats.update_graph_statistics(g),
                Some(EventType::StatisticsSummary(s)) => {
                    self.stats.update_statistics(s);
                    self.has_stats = true;
                }
                _ => (),
            }
        }
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.heading("ALVR  /  Direct");
                for (i, name) in ["Video", "Audio", "Statistics"].iter().enumerate() {
                    ui.selectable_value(&mut self.tab, i, *name);
                }
            });
            ui.separator();
            if self.values.is_null() {
                ui.label("Waiting for ALVR Beam Streamer in Direct mode.");
                if self.tab == 1 {
                    microphone_setup(ui);
                }
                return;
            }
            if self.rate > 0 {
                ui.label(format!("Streaming at {} x {} per eye, {} Hz  /  Reconnect for resolution, refresh or audio changes.", self.size.0, self.size.1, self.rate));
            } else {
                ui.label("Changes apply on the next Beam connection.");
            }
            if self.tab == 2 {
                if self.has_stats { self.stats.ui(ui); }
                else { ui.label("Connect the Beam to view streaming statistics."); }
                return;
            }
            let video = self.tab == 0;
            if video {
                let selected = self.values["video"]["adapter_index"].as_u64().unwrap_or(0) as u32;
                let mut next = selected;
                let automatic = "Auto - high performance";
                ui.horizontal(|ui| {
                    ui.label("Encoding GPU");
                    let label = if selected == 0 { automatic } else {
                        self.adapters.iter().find(|(id,_)| *id == selected)
                            .map(|(_,name)| name.as_str()).unwrap_or("Unavailable GPU")
                    };
                    egui::ComboBox::from_id_salt("encoder_adapter").selected_text(label).show_ui(ui, |ui| {
                        ui.selectable_value(&mut next, 0, automatic);
                        for (id, name) in &self.adapters { ui.selectable_value(&mut next, *id, name); }
                    });
                    ui.label("Applies on reconnect");
                });
                if next != selected {
                    self.requests.send(ServerRequest::SetValues(vec![PathValuePair {
                        path: parse_path("session_settings.video.adapter_index"), value: json!(next),
                    }])).ok();
                }
                ui.label("H.264  /  Native NVENC: Constant or Adaptive (auto), 5-200 Mbps. FFmpeg uses the constant value on reconnect.");
                ui.horizontal_wrapped(|ui| {
                    if ui.button("Use device resolution").clicked() {
                        let change = |key: &str, value| PathValuePair {
                            path: parse_path(&format!("session_settings.video.transcoding_view_resolution.{key}")), value
                        };
                        self.requests.send(ServerRequest::SetValues(vec![
                            change("variant", json!("Scale")), change("Scale", json!(1.0))
                        ])).ok();
                    }
                    ui.label("Scale 1.0 uses the Beam's suggestion, capped at 1920 pixels per eye. FPS follows display support.");
                });
            } else {
                if let Some(path) = &self.capture_file {
                    let mut all_apps = path.is_file();
                    if ui.checkbox(&mut all_apps, "Capture all PC apps before speaker mute").changed() {
                        self.capture_error = if all_apps {
                            std::fs::write(path, b"").is_err()
                        } else {
                            std::fs::remove_file(path).is_err()
                        };
                    }
                    if self.capture_error {
                        ui.colored_label(egui::Color32::LIGHT_RED, "Could not save the audio preference.");
                    }
                    if all_apps {
                        ui.label("Captures playback on all Windows outputs. Device selects which output to mute. Requires Windows 11 or build 20348+.");
                    } else {
                        ui.label("Captures the selected output only. Some drivers also silence the stream when muted.");
                    }
                }
                let mut mic = self.values["audio"]["microphone"]["enabled"].as_bool().unwrap_or(false);
                if ui.checkbox(&mut mic, "Headset microphone via VB-CABLE").changed() {
                    self.requests.send(ServerRequest::SetValues(vec![
                        PathValuePair { path: parse_path("session_settings.audio.microphone.content.devices.variant"), value: json!("VBCable") },
                        PathValuePair { path: parse_path("session_settings.audio.microphone.enabled"), value: json!(mic) },
                    ])).ok();
                }
                microphone_setup(ui);
                ui.label("Reconnect to apply. Select CABLE Output as your app's microphone, then enable Mic on the Beam.");
                if mic {
                    ui.label("If VB-CABLE is missing, the mic stays off. To avoid echo, all-app capture excludes the Streamer and apps it launches.");
                }
            }
            egui::ScrollArea::vertical().id_salt(self.tab).show(ui, |ui| {
                egui::Grid::new(self.tab).striped(true).num_columns(2).min_col_width(300.0).show(ui, |ui| {
                    let (control, values) = if video {
                        (&mut self.video, &mut self.values["video"])
                    } else { (&mut self.audio, &mut self.values["audio"]) };
                    if let Some(change) = control.ui(ui, values, false) {
                        self.requests.send(ServerRequest::SetValues(vec![change])).ok();
                    }
                    ui.end_row();
                });
            });
        });
    }
}

fn main() -> eframe::Result {
    eframe::run_native(
        "ALVR Dashboard - Beam Direct",
        eframe::NativeOptions {
            viewport: egui::ViewportBuilder::default().with_inner_size([960.0, 680.0]),
            ..Default::default()
        },
        Box::new(|cc| Ok(Box::new(Dashboard::new(&cc.egui_ctx)))),
    )
}
