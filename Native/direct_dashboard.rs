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
                    // Show the constant image target next to depth, not twice.
                    for entry in entries.iter_mut().filter(|e| e.name == "mode") {
                        if let SchemaNode::Choice { variants, .. } = &mut entry.content {
                            for choice in variants.iter_mut().filter(|v| v.name == "ConstantMbps") {
                                choice.content = None;
                            }
                        }
                    }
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

#[derive(Clone, PartialEq, serde::Deserialize, serde::Serialize)]
struct EncoderSettings {
    #[serde(rename = "Backend")]
    backend: String,
    #[serde(rename = "Preset")]
    preset: u8,
    #[serde(rename = "SpatialAQ")]
    aq: u8,
}

impl Default for EncoderSettings {
    fn default() -> Self {
        Self { backend: "auto".into(), preset: 1, aq: 0 }
    }
}

const ENCODERS: [(&str, &str); 5] = [
    ("auto", "Auto"),
    ("native", "Native NVIDIA NVENC"),
    ("h264_nvenc", "FFmpeg NVIDIA NVENC"),
    ("h264_mf", "FFmpeg Media Foundation"),
    ("libx264", "FFmpeg x264 (CPU)"),
];

impl EncoderSettings {
    fn load(path: &std::path::Path) -> Self {
        std::fs::read(path).ok()
            .and_then(|data| serde_json::from_slice::<Self>(&data).ok())
            .filter(|s| ENCODERS.iter().any(|(key, _)| *key == s.backend)
                && (1..=7).contains(&s.preset) && s.aq <= 15)
            .unwrap_or_default()
    }

    fn ui(&mut self, ui: &mut egui::Ui, pinned: bool, forced: bool) {
        ui.horizontal_wrapped(|ui| {
            ui.label("H.264 encoder");
            ui.add_enabled_ui(!pinned && !forced, |ui| {
                let name = ENCODERS.iter().find(|(key, _)| *key == self.backend).unwrap().1;
                egui::ComboBox::from_id_salt("direct_backend").selected_text(name).show_ui(ui, |ui| {
                    for (key, label) in ENCODERS {
                        ui.selectable_value(&mut self.backend, key.to_owned(), label);
                    }
                });
            });
            ui.label(if pinned {
                "Selected GPU takes priority. Choose Auto GPU to switch encoders."
            } else if forced {
                "Overridden by ALVR_BEAM_ENCODER."
            } else {
                "Reconnect to apply. FFmpeg uses CPU readback."
            });
        });
        if pinned || (!forced && matches!(self.backend.as_str(), "auto" | "native")) {
            ui.horizontal_wrapped(|ui| {
                ui.label("Native NVENC only");
                egui::ComboBox::from_id_salt("nvenc_preset").selected_text(format!("P{}", self.preset))
                    .show_ui(ui, |ui| {
                        for p in 1..=7 {
                            ui.selectable_value(&mut self.preset, p, format!("P{p}"));
                        }
                    });
                ui.label("P1 fastest / P7 highest quality");
                ui.add(egui::Slider::new(&mut self.aq, 0..=15).text("Spatial AQ (0 = off)"))
                    .on_hover_text("Redistribute bits within each frame. Try 8 for colour artifacts on black. Check latency after reconnecting.");
            });
        }
    }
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
    depth_drag: Option<u32>,
    image_drag: Option<u32>,
    depth_rate_drag: Option<f32>,
    summary: Option<(std::time::Instant, alvr_events::StatisticsSummary)>,
    encoder_file: std::path::PathBuf,
    encoder: EncoderSettings,
    saved_encoder: EncoderSettings,
    forced_encoder: bool,
    encoder_error: bool,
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
        let encoder_file = std::env::var_os("LOCALAPPDATA")
            .map(|base| std::path::PathBuf::from(base).join("AVTL").join("Direct").join("encoder.json"))
            .unwrap_or_default();
        let encoder = EncoderSettings::load(&encoder_file);
        Self {
            encoder_file,
            forced_encoder: std::env::var("ALVR_BEAM_ENCODER").is_ok_and(|v| v != "auto"),
            saved_encoder: encoder.clone(),
            encoder,
            encoder_error: false,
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
            depth_drag: None,
            image_drag: None,
            depth_rate_drag: None,
            summary: None,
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
                    self.depth_drag = None;
                    self.image_drag = None;
                    self.depth_rate_drag = None;
                    self.summary = None;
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
                        self.summary = None;
                        self.stats = statistics::StatisticsTab::new();
                        self.has_stats = false;
                        self.rate = rate;
                    }
                }
                Some(EventType::GraphStatistics(g)) => self.stats.update_graph_statistics(g),
                Some(EventType::StatisticsSummary(s)) => {
                    self.summary = Some((std::time::Instant::now(), s.clone()));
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
                if self.tab != 1 {
                    let recent = self.summary.as_ref().filter(|(t, _)| t.elapsed() < Duration::from_secs(2));
                    if let Some((_, s)) = recent {
                        if let Some([image, depth]) = s.beam_video_mbps {
                            let [w, h] = s.beam_depth_size;
                            let grid = if w > 0 { format!("{w} × {h} per eye") } else { "no map".into() };
                            ui.strong(format!("Sent   Image {image:.2} Mbps   ·   Depth {depth:.2} Mbps ({grid})   ·   Total {:.2} Mbps", image + depth))
                                .on_hover_text("Video payload sent by the PC. Excludes audio, transport headers and retransmissions.");
                        } else {
                            ui.label("Update the Direct server to see separate image and depth rates.");
                        }
                        if let Some([upload, clear, project, draw, total]) = s.beam_gpu_us {
                            let ms = |us| if us == 0 { "n/a".to_string() } else { format!("{:.2}", us as f32 / 1000.) };
                            ui.label(format!("Beam GPU (ms)   Upload {}   ·   Clear {}   ·   Project {}   ·   Draw {}   ·   App {}",
                                ms(upload), ms(clear), ms(project), ms(draw), ms(total)));
                        }
                    } else {
                        ui.label("Waiting for current video measurements...");
                    }
                }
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
                self.encoder.ui(ui, selected != 0, self.forced_encoder);
                if self.encoder != self.saved_encoder && !ui.input(|i| i.pointer.any_down()) {
                    let temp = self.encoder_file.with_extension("json.tmp");
                    self.encoder_error = std::fs::write(&temp, json!(self.encoder).to_string())
                        .and_then(|_| std::fs::rename(temp, &self.encoder_file)).is_err();
                    if self.encoder_error {
                        self.encoder = self.saved_encoder.clone();
                    } else {
                        self.saved_encoder = self.encoder.clone();
                    }
                }
                if self.encoder_error {
                    ui.colored_label(egui::Color32::LIGHT_RED, "Could not save encoder settings.");
                }
                ui.label("Native NVENC: Constant or Adaptive, 5-200 Mbps. FFmpeg uses the constant value on reconnect.");
                let mut pacing = self.values["video"]["enforce_server_frame_pacing"].as_bool().unwrap_or(false);
                if ui.checkbox(&mut pacing, "Smooth frame pacing").changed() {
                    self.requests.send(ServerRequest::SetValues(vec![PathValuePair {
                        path: parse_path("session_settings.video.enforce_server_frame_pacing"), value: json!(pacing),
                    }])).ok();
                }
                ui.label("Applies live. Space out early application frames by up to 6 ms. Late frames do not wait.");
                let video = &self.values["video"];
                let mode = &video["bitrate"]["mode"];
                let constant = mode["variant"] == "ConstantMbps";
                let saved_image = mode["ConstantMbps"].as_u64().unwrap_or(30).clamp(5,200) as u32;
                let mut image = self.image_drag.take().unwrap_or(saved_image);
                let saved_depth = video["depth_bitrate_mbps"].as_f64().map(|v| v as f32);
                let mut depth = self.depth_rate_drag.take().or(saved_depth).unwrap_or(5.);
                ui.horizontal_wrapped(|ui| {
                    ui.label("Image bitrate");
                    let slider = ui.add(egui::Slider::new(&mut image, 5..=200).suffix(" Mbps"));
                    if slider.dragged() {
                        self.image_drag = Some(image);
                    } else if image != saved_image {
                        self.requests.send(ServerRequest::SetValues(vec![PathValuePair {
                            path: parse_path("session_settings.video.bitrate.mode.ConstantMbps"), value: json!(image),
                        }])).ok();
                    }
                    ui.label(if constant { "Colour target" } else { "NVENC adaptive • slider sets FFmpeg fallback" });
                });
                if let Some(saved) = saved_depth {
                    ui.horizontal_wrapped(|ui| {
                        ui.label("Depth bitrate");
                        let slider = ui.add(egui::Slider::new(&mut depth, 0.1..=100.0).suffix(" Mbps").fixed_decimals(1));
                        if slider.dragged() {
                            self.depth_rate_drag = Some(depth);
                        } else if depth != saved {
                            self.requests.send(ServerRequest::SetValues(vec![PathValuePair {
                                path: parse_path("session_settings.video.depth_bitrate_mbps"), value: json!(depth),
                            }])).ok();
                        }
                        if constant {
                            ui.label(format!("Combined target with depth: {:.1} Mbps", image as f32 + depth));
                        } else {
                            ui.label("In addition to adaptive image bitrate");
                        }
                    });
                } else {
                    ui.label("Update the Direct server to use independent bitrate targets.");
                }
                ui.horizontal_wrapped(|ui| {
                    let saved = video["depth_resolution_percent"].as_u64().unwrap_or(100) as u32;
                    let mut percent = self.depth_drag.take().unwrap_or(saved);
                    ui.label("Max depth resolution");
                    let slider = ui.add(egui::Slider::new(&mut percent, 5..=100).suffix("%"));
                    if slider.dragged() {
                        self.depth_drag = Some(percent);
                    } else if percent != saved {
                        self.requests.send(ServerRequest::SetValues(vec![PathValuePair {
                            path: parse_path("session_settings.video.depth_resolution_percent"), value: json!(percent),
                        }])).ok();
                    }
                    if self.rate > 0 {
                        let dim = |pixels: u32| (pixels * percent).div_ceil(100);
                        ui.label(format!("Up to {} x {} per eye", dim(self.size.0), dim(self.size.1)));
                    }
                });
                ui.label("Depth scales down to meet its own target. Neither slider is a hard traffic cap.");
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
