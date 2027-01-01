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
use eframe::egui::{self, Color32, RichText};
use serde_json::{json, Value};
use std::{sync::mpsc, thread, time::Duration};
use tungstenite::{client::IntoClientRequest, Message};

fn settings(name: &str) -> SettingControl {
    let root = if name == "audio" { "audio" } else { "video" };
    let path = match name {
        "bitrate" => "video.bitrate",
        "adaptive" => "video.bitrate.mode.Adaptive",
        _ => root,
    };
    let SchemaNode::Section { entries, .. } = Settings::schema(alvr_session::session_settings_default())
    else {
        unreachable!()
    };
    let mut schema = entries.into_iter().find(|e| e.name == root).unwrap().content;
    if matches!(name, "adaptive" | "bitrate") {
        let SchemaNode::Section { entries, .. } = schema else {
            unreachable!()
        };
        schema = entries.into_iter().find(|e| e.name == "bitrate").unwrap().content;
        if name == "adaptive" {
            let SchemaNode::Section { entries, .. } = schema else {
                unreachable!()
            };
            let mode = entries.into_iter().find(|e| e.name == "mode").unwrap();
            let SchemaNode::Choice { variants, .. } = mode.content else {
                unreachable!()
            };
            schema = variants
                .into_iter()
                .find(|v| v.name == "Adaptive")
                .unwrap()
                .content
                .unwrap();
        }
    }
    if let SchemaNode::Section {
        entries,
        gui_collapsible,
    } = &mut schema
    {
        *gui_collapsible = false;
        entries.retain(|e| match name {
            "video" => matches!(e.name.as_str(), "transcoding_view_resolution" | "preferred_fps"),
            "audio" => e.name == "game_audio",
            "bitrate" => matches!(e.name.as_str(), "adapt_to_framerate" | "history_size"),
            _ => true,
        });
        for entry in entries {
            entry.flags.remove("steamvr-restart");
        }
    }
    SettingControl::new(
        NestingInfo {
            path: parse_path(&format!("session_settings.{path}")),
            indentation_level: 0,
        },
        schema,
    )
}

const MUTED: Color32 = Color32::from_rgb(174, 188, 205);
const BLUE: Color32 = Color32::from_rgb(123, 188, 255);
const GREEN: Color32 = Color32::from_rgb(114, 222, 187);

fn hint(ui: &mut egui::Ui, text: impl Into<String>) {
    ui.label(RichText::new(text.into()).size(13.).color(MUTED));
}

fn section(ui: &mut egui::Ui, title: &str, timing: &str, body: impl FnOnce(&mut egui::Ui)) {
    egui::Frame::new()
        .fill(Color32::from_rgb(34, 38, 45))
        .corner_radius(10)
        .inner_margin(15)
        .show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.horizontal_wrapped(|ui| {
                ui.label(RichText::new(title).strong().size(17.));
                if !timing.is_empty() {
                    ui.label(RichText::new(timing).color(BLUE).size(12.));
                }
            });
            ui.add_space(2.);
            body(ui);
        });
}

fn row(ui: &mut egui::Ui, label: &str, body: impl FnOnce(&mut egui::Ui)) {
    ui.horizontal_wrapped(|ui| {
        ui.allocate_ui_with_layout(
            egui::vec2(155., 25.),
            egui::Layout::left_to_right(egui::Align::Center),
            |ui| {
                ui.set_min_width(155.);
                ui.label(label);
            },
        );
        ui.spacing_mut().slider_width = (ui.available_width() - 110.).clamp(105., 320.);
        body(ui);
    });
}

fn controls_grid(
    ui: &mut egui::Ui,
    name: &str,
    control: &mut SettingControl,
    values: &mut Value,
    requests: &mpsc::Sender<ServerRequest>,
) {
    egui::ScrollArea::horizontal()
        .id_salt(("wide", name))
        .show(ui, |ui| {
            egui::Grid::new(name)
                .striped(true)
                .num_columns(2)
                .min_col_width(140.)
                .show(ui, |ui| {
                    if let Some(change) = control.ui(ui, values, false) {
                        requests.send(ServerRequest::SetValues(vec![change])).ok();
                    }
                    ui.end_row();
                });
        });
}

fn video_value(requests: &mpsc::Sender<ServerRequest>, key: &str, value: Value) {
    requests
        .send(ServerRequest::SetValues(vec![PathValuePair {
            path: parse_path(&format!("session_settings.video.{key}")),
            value,
        }]))
        .ok();
}

fn microphone_setup(ui: &mut egui::Ui) {
    ui.horizontal_wrapped(|ui| {
        ui.label("First time on this PC? The glasses microphone requires a virtual audio driver.");
        ui.hyperlink_to("Download VB-CABLE", "https://vb-audio.com/Cable/");
    });
    ui.label(
        "Install the Windows driver and restart the PC. Keep your normal speakers as the default output.",
    );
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
        Self {
            backend: "auto".into(),
            preset: 1,
            aq: 0,
        }
    }
}

const ENCODERS: &[(&str, &str)] = &[
    ("auto", "Auto"),
    #[cfg(not(target_arch = "aarch64"))]
    ("native", "Native NVIDIA NVENC"),
    #[cfg(not(target_arch = "aarch64"))]
    ("h264_nvenc", "FFmpeg NVIDIA NVENC"),
    ("h264_mf", "FFmpeg Media Foundation"),
    ("libx264", "FFmpeg x264 (CPU)"),
];

impl EncoderSettings {
    fn load(path: &std::path::Path) -> Self {
        std::fs::read(path)
            .ok()
            .and_then(|data| serde_json::from_slice::<Self>(&data).ok())
            .filter(|s| {
                ENCODERS.iter().any(|(key, _)| *key == s.backend)
                    && (1..=7).contains(&s.preset)
                    && s.aq <= 15
            })
            .unwrap_or_default()
    }

    fn ui(&mut self, ui: &mut egui::Ui, pinned: bool, forced: bool) {
        row(ui, "H.264 encoder", |ui| {
            ui.add_enabled_ui(!pinned && !forced, |ui| {
                let name = ENCODERS.iter().find(|(key, _)| *key == self.backend).unwrap().1;
                egui::ComboBox::from_id_salt("direct_backend")
                    .selected_text(name)
                    .show_ui(ui, |ui| {
                        for &(key, label) in ENCODERS {
                            ui.selectable_value(&mut self.backend, key.to_owned(), label);
                        }
                    });
            });
        });
        if pinned {
            hint(
                ui,
                "The selected GPU determines the encoder. Choose Auto GPU to switch.",
            );
        } else if forced {
            hint(ui, "Encoder overridden by ALVR_BEAM_ENCODER.");
        }
        if !cfg!(target_arch = "aarch64") && (pinned || (!forced && matches!(self.backend.as_str(), "auto" | "native"))) {
            row(ui, "NVENC preset", |ui| {
                egui::ComboBox::from_id_salt("nvenc_preset")
                    .selected_text(format!("P{}", self.preset))
                    .show_ui(ui, |ui| {
                        for p in 1..=7 {
                            ui.selectable_value(&mut self.preset, p, format!("P{p}"));
                        }
                    });
                hint(ui, "P1 fastest  ·  P7 highest quality");
            });
            row(ui, "NVENC spatial AQ", |ui| {
                ui.add(egui::Slider::new(&mut self.aq, 0..=15))
                    .on_hover_text("With AQ enabled, Direct also increases H.264 colour precision to reduce tint near black.");
                hint(ui, "0 off  ·  Try 8 for dark backgrounds");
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
    host: String,
    clients: Vec<(String, bool)>,
    tab: usize,
    video: SettingControl,
    bitrate: SettingControl,
    adaptive: SettingControl,
    requested_mbps: Option<f32>,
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
                socket.set_read_timeout(Some(Duration::from_millis(250))).ok();
                let mut req = "ws://127.0.0.1:18082/api/events".into_client_request().unwrap();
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
                        Err(tungstenite::Error::Io(e)) if e.kind() == std::io::ErrorKind::WouldBlock => {
                            thread::sleep(Duration::from_millis(15))
                        }
                        Ok(Message::Close(_)) | Err(_) => break,
                        _ => (),
                    }
                }
            }
        });
        Self::with_channels(events, requests)
    }

    fn with_channels(
        events: mpsc::Receiver<Option<EventType>>,
        requests: mpsc::Sender<ServerRequest>,
    ) -> Self {
        let encoder_file = std::env::var_os("LOCALAPPDATA")
            .map(|base| {
                std::path::PathBuf::from(base)
                    .join("AVTL")
                    .join("Direct")
                    .join("encoder.json")
            })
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
            host: std::env::var("ALVR_BEAM_HOST_DETAILS")
                .unwrap_or_else(|_| "See ALVR Beam Streamer for host addresses.".into()),
            clients: Vec::new(),
            adapters: std::env::args()
                .skip(1)
                .filter_map(|arg| {
                    let (id, name) = arg.split_once(':')?;
                    Some((id.parse().ok()?, name.to_owned()))
                })
                .collect(),
            tab: 0,
            video: settings("video"),
            bitrate: settings("bitrate"),
            adaptive: settings("adaptive"),
            requested_mbps: None,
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
                    self.clients.clear();
                    self.rate = 0;
                    self.has_stats = false;
                    self.depth_drag = None;
                    self.image_drag = None;
                    self.depth_rate_drag = None;
                    self.summary = None;
                    self.requested_mbps = None;
                    self.stats = statistics::StatisticsTab::new();
                }
                Some(EventType::Session(s)) => {
                    self.clients = s
                        .client_connections
                        .iter()
                        .map(|(id, client)| (id.clone(), client.trusted))
                        .collect();
                    self.clients.sort_by_key(|(_, trusted)| *trusted);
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
                        self.requested_mbps = None;
                        self.summary = None;
                        self.stats = statistics::StatisticsTab::new();
                        self.has_stats = false;
                        self.rate = rate;
                    }
                }
                Some(EventType::GraphStatistics(g)) => {
                    let requested = g.bitrate_directives.requested_bitrate_bps;
                    self.requested_mbps = (requested.is_finite() && requested > 0.)
                        .then(|| (requested / 1e6).clamp(5., 200.));
                    self.stats.update_graph_statistics(g);
                }
                Some(EventType::StatisticsSummary(s)) => {
                    self.summary = Some((std::time::Instant::now(), s.clone()));
                    self.stats.update_statistics(s);
                    self.has_stats = true;
                }
                _ => (),
            }
        }
        self.page(ctx);
    }
}

impl Dashboard {
    fn page(&mut self, ctx: &egui::Context) {
        egui::CentralPanel::default()
            .frame(
                egui::Frame::new()
                    .fill(Color32::from_rgb(23, 26, 32))
                    .inner_margin(14),
            )
            .show(ctx, |ui| {
                ui.spacing_mut().item_spacing = egui::vec2(10., 9.);
                ui.spacing_mut().button_padding = egui::vec2(10., 6.);
                ui.horizontal_wrapped(|ui| {
                    ui.label(RichText::new("ALVR  /  Direct").size(19.).strong());
                    ui.add_space(9.);
                    for (i, name) in ["Video", "Audio", "Statistics", "Connections"].iter().enumerate() {
                        ui.selectable_value(&mut self.tab, i, *name);
                    }
                    if self.rate > 0 {
                        ui.label(
                            RichText::new(format!(
                                "{} × {} per eye   ·   {} Hz",
                                self.size.0, self.size.1, self.rate
                            ))
                            .color(GREEN),
                        );
                    }
                });
                if self.clients.iter().any(|(_, trusted)| !trusted) {
                    hint(ui, "New client: match the ID in ALVR Beam Streamer and choose Trust & connect.");
                }
                ui.separator();
                if self.tab == 2 {
                    // ALVR's StatisticsTab owns its scroll area.
                    if self.has_stats {
                        ui.collapsing("Live rates and Beam GPU timings", |ui| self.live_metrics(ui));
                        self.stats.ui(ui);
                    } else {
                        hint(ui, "Connect the Beam to view streaming statistics.");
                    }
                    return;
                }
                egui::ScrollArea::vertical()
                    .id_salt(("settings", self.tab))
                    .auto_shrink([false, false])
                    .show(ui, |ui| {
                        ui.set_max_width((ui.available_width() - 12.).max(1.));
                        if self.tab == 3 {
                            ui.heading("Host details");
                            ui.label(&self.host);
                            hint(ui, "Addresses at launch. See ALVR Beam Streamer for live changes.");
                            ui.separator();
                            ui.heading("Direct clients");
                            hint(ui, "Scan on the same Wi-Fi or enter this PC's VPN IPv4 address on the Beam. Approve new IDs in ALVR Beam Streamer.");
                            for (id, trusted) in &self.clients {
                                let status = if *trusted { "Trusted" } else { "Not trusted" };
                                ui.label(format!("{id}  /  {status}"));
                            }
                        } else if self.values.is_null() {
                            hint(ui, "Waiting for ALVR Beam Streamer in Direct mode.");
                            if self.tab == 1 {
                                microphone_setup(ui);
                            }
                        } else if self.tab == 0 {
                            self.live_metrics(ui);
                            self.rates(ui);
                            self.encoding(ui);
                            self.display_settings(ui);
                        } else {
                            self.audio_settings(ui);
                        }
                        ui.add_space(8.);
                    });
            });
    }

    fn live_metrics(&self, ui: &mut egui::Ui) {
        if self.rate == 0 {
            hint(ui, "Not streaming. Changes apply on the next Beam connection.");
            return;
        }
        let Some((_, s)) = self
            .summary
            .as_ref()
            .filter(|(t, _)| t.elapsed() < Duration::from_secs(2))
        else {
            hint(ui, "Waiting for current video measurements...");
            return;
        };
        egui::Frame::new()
            .fill(Color32::from_rgb(31, 45, 60))
            .corner_radius(10)
            .inner_margin(14)
            .show(ui, |ui| {
                ui.set_min_width(ui.available_width());
                if let Some([image, depth]) = s.beam_video_mbps {
                    let [w, h] = s.beam_depth_size;
                    let grid = if w > 0 {
                        format!("{w} × {h}")
                    } else {
                        "No map".into()
                    };
                    let metrics = [
                        ("Image sent", format!("{image:.2} Mbps")),
                        ("Depth sent", format!("{depth:.2} Mbps")),
                        ("Total sent", format!("{:.2} Mbps", image + depth)),
                        ("Depth per eye", grid),
                    ];
                    let count = if ui.available_width() < 560. { 2 } else { 4 };
                    for line in metrics.chunks(count) {
                        ui.columns(count, |cols| {
                            for (col, (title, value)) in cols.iter_mut().zip(line) {
                                col.spacing_mut().item_spacing.y = 3.;
                                hint(col, *title);
                                col.label(RichText::new(value).strong().size(17.));
                            }
                        });
                    }
                } else {
                    hint(
                        ui,
                        "Update the Direct server to see separate image and depth rates.",
                    );
                }
                if let Some(times) = s.beam_gpu_us {
                    ui.horizontal_wrapped(|ui| {
                        ui.label(RichText::new("Beam GPU · ms").color(BLUE));
                        for (name, us) in ["Upload", "Clear", "Project", "Draw", "App"].iter().zip(times) {
                            let value = if us == 0 {
                                "—".into()
                            } else {
                                format!("{:.2}", us as f32 / 1000.)
                            };
                            hint(ui, format!("{name} {value}"));
                        }
                    });
                }
            });
    }

    fn encoding(&mut self, ui: &mut egui::Ui) {
        section(ui, "Encoding", "On reconnect", |ui| {
            let selected = self.values["video"]["adapter_index"].as_u64().unwrap_or(0) as u32;
            let mut next = selected;
            let automatic = "Auto - high performance";
            row(ui, "Encoding GPU", |ui| {
                let label = if selected == 0 {
                    automatic
                } else {
                    self.adapters
                        .iter()
                        .find(|(id, _)| *id == selected)
                        .map(|(_, name)| name.as_str())
                        .unwrap_or("Unavailable GPU")
                };
                egui::ComboBox::from_id_salt("encoder_adapter")
                    .selected_text(label)
                    .show_ui(ui, |ui| {
                        ui.selectable_value(&mut next, 0, automatic);
                        for (id, name) in &self.adapters {
                            ui.selectable_value(&mut next, *id, name);
                        }
                    });
            });
            if next != selected {
                self.requests
                    .send(ServerRequest::SetValues(vec![PathValuePair {
                        path: parse_path("session_settings.video.adapter_index"),
                        value: json!(next),
                    }]))
                    .ok();
            }
            self.encoder.ui(ui, selected != 0, self.forced_encoder);
            if self.encoder != self.saved_encoder && !ui.input(|i| i.pointer.any_down()) {
                let temp = self.encoder_file.with_extension("json.tmp");
                self.encoder_error = std::fs::write(&temp, json!(self.encoder).to_string())
                    .and_then(|_| std::fs::rename(temp, &self.encoder_file))
                    .is_err();
                if self.encoder_error {
                    self.encoder = self.saved_encoder.clone();
                } else {
                    self.saved_encoder = self.encoder.clone();
                }
            }
            if self.encoder_error {
                ui.colored_label(egui::Color32::LIGHT_RED, "Could not save encoder settings.");
            }
        });
    }

    fn rates(&mut self, ui: &mut egui::Ui) {
        let video = &mut self.values["video"];
        let pinned = video["adapter_index"].as_u64().unwrap_or(0) != 0;
        let ffmpeg = cfg!(target_arch = "aarch64") ||
            !pinned && (self.forced_encoder || !matches!(self.encoder.backend.as_str(), "auto" | "native"));
        section(
            ui,
            "Bitrate & depth",
            if self.rate == 0 { "Next connection" } else { "Live" },
            |ui| {
                let mut adaptive = video["bitrate"]["mode"]["variant"] == "Adaptive";
                let was_adaptive = adaptive;
                row(ui, "Image mode", |ui| {
                    ui.selectable_value(&mut adaptive, false, "Constant");
                    ui.add_enabled_ui(!ffmpeg, |ui| {
                        ui.selectable_value(&mut adaptive, true, "Adaptive");
                    })
                    .response
                    .on_disabled_hover_text("Adaptive image rate requires native NVENC.");
                });
                if adaptive != was_adaptive {
                    let variant = json!(if adaptive { "Adaptive" } else { "ConstantMbps" });
                    video["bitrate"]["mode"]["variant"] = variant.clone();
                    video_value(&self.requests, "bitrate.mode.variant", variant);
                    self.requested_mbps = None;
                }
                if ffmpeg {
                    hint(
                        ui,
                        "FFmpeg uses the constant target on reconnect. Adaptive requires native NVENC.",
                    );
                } else if adaptive {
                    ui.collapsing("Adaptive limits and latency", |ui| {
                        controls_grid(
                            ui,
                            "adaptive",
                            &mut self.adaptive,
                            &mut video["bitrate"]["mode"]["Adaptive"],
                            &self.requests,
                        );
                    });
                    let rate = self
                        .requested_mbps
                        .filter(|_| {
                            self.rate > 0
                                && self
                                    .summary
                                    .as_ref()
                                    .is_some_and(|(t, _)| t.elapsed() < Duration::from_secs(2))
                        })
                        .map(|v| format!("NVENC target: {v:.1} Mbps  ·  Adjusts to network and latency"))
                        .unwrap_or_else(|| {
                            "Native NVENC adjusts to network and latency conditions.".into()
                        });
                    hint(ui, rate);
                }
                let mode = &video["bitrate"]["mode"];
                let constant = !adaptive || ffmpeg;
                let saved_image = mode["ConstantMbps"].as_u64().unwrap_or(30).clamp(5, 200) as u32;
                let mut image = self.image_drag.take().unwrap_or(saved_image);
                let saved_depth = video["depth_bitrate_mbps"].as_f64().map(|v| v as f32);
                let mut depth = self.depth_rate_drag.take().or(saved_depth).unwrap_or(5.);
                if constant || self.encoder.backend == "auto" || pinned {
                    row(
                        ui,
                        if constant {
                            "Image bitrate"
                        } else {
                            "FFmpeg fallback"
                        },
                        |ui| {
                            let slider = ui.add(egui::Slider::new(&mut image, 5..=200).suffix(" Mbps"));
                            if slider.dragged() {
                                self.image_drag = Some(image);
                            } else if image != saved_image {
                                video_value(&self.requests, "bitrate.mode.ConstantMbps", json!(image));
                            }
                        },
                    );
                }
                if let Some(saved) = saved_depth {
                    row(ui, "Depth bitrate", |ui| {
                        let slider = ui.add(
                            egui::Slider::new(&mut depth, 0.1..=100.0)
                                .suffix(" Mbps")
                                .fixed_decimals(1),
                        );
                        if slider.dragged() {
                            self.depth_rate_drag = Some(depth);
                        } else if depth != saved {
                            video_value(&self.requests, "depth_bitrate_mbps", json!(depth));
                        }
                    });
                    if constant {
                        hint(
                            ui,
                            format!("Combined target with depth: {:.1} Mbps", image as f32 + depth),
                        );
                    } else {
                        hint(
                            ui,
                            "Depth has a separate budget and does not reduce the image target.",
                        );
                    }
                } else {
                    ui.label("Update the Direct server to use independent bitrate targets.");
                }
                row(ui, "Max depth resolution", |ui| {
                    let saved = video["depth_resolution_percent"].as_u64().unwrap_or(100) as u32;
                    let mut percent = self.depth_drag.take().unwrap_or(saved);
                    let slider = ui.add(egui::Slider::new(&mut percent, 5..=100).suffix("%"));
                    if slider.dragged() {
                        self.depth_drag = Some(percent);
                    } else if percent != saved {
                        video_value(&self.requests, "depth_resolution_percent", json!(percent));
                    }
                    if self.rate > 0 {
                        let dim = |pixels: u32| (pixels * percent).div_ceil(100);
                        hint(
                            ui,
                            format!("Up to {} × {} per eye", dim(self.size.0), dim(self.size.1)),
                        );
                    }
                });
                let mut pacing = video["enforce_server_frame_pacing"].as_bool().unwrap_or(false);
                if ui
                    .checkbox(&mut pacing, "Smooth frame pacing")
                    .on_hover_text("Space out early frames by up to 6 ms. Late frames do not wait.")
                    .changed()
                {
                    video_value(&self.requests, "enforce_server_frame_pacing", json!(pacing));
                }
                if !ffmpeg {
                    ui.collapsing("Advanced image timing", |ui| {
                        controls_grid(
                            ui,
                            "timing",
                            &mut self.bitrate,
                            &mut video["bitrate"],
                            &self.requests,
                        );
                    });
                }
            },
        );
    }

    fn display_settings(&mut self, ui: &mut egui::Ui) {
        section(ui, "Resolution & refresh", "On reconnect", |ui| {
            ui.horizontal_wrapped(|ui| {
                if ui.button("Use device resolution").clicked() {
                    let change = |key: &str, value| PathValuePair {
                        path: parse_path(&format!(
                            "session_settings.video.transcoding_view_resolution.{key}"
                        )),
                        value,
                    };
                    self.requests
                        .send(ServerRequest::SetValues(vec![
                            change("variant", json!("Scale")),
                            change("Scale", json!(1.0)),
                        ]))
                        .ok();
                }
                hint(ui, "Use the Beam's suggested size, up to 1920 pixels per eye.");
            });
            controls_grid(
                ui,
                "resolution",
                &mut self.video,
                &mut self.values["video"],
                &self.requests,
            );
        });
    }

    fn audio_settings(&mut self, ui: &mut egui::Ui) {
        section(ui, "PC audio", "On reconnect", |ui| {
            if let Some(path) = &self.capture_file {
                let mut all_apps = path.is_file();
                if ui
                    .checkbox(&mut all_apps, "Capture all PC apps before speaker mute")
                    .changed()
                {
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
            controls_grid(
                ui,
                "audio",
                &mut self.audio,
                &mut self.values["audio"],
                &self.requests,
            );
        });
        section(ui, "Glasses microphone", "On reconnect", |ui| {
            let mut mic = self.values["audio"]["microphone"]["enabled"]
                .as_bool()
                .unwrap_or(false);
            if ui.checkbox(&mut mic, "Headset microphone via VB-CABLE").changed() {
                self.requests
                    .send(ServerRequest::SetValues(vec![
                        PathValuePair {
                            path: parse_path("session_settings.audio.microphone.content.devices.variant"),
                            value: json!("VBCable"),
                        },
                        PathValuePair {
                            path: parse_path("session_settings.audio.microphone.enabled"),
                            value: json!(mic),
                        },
                    ]))
                    .ok();
            }
            microphone_setup(ui);
            ui.label("Reconnect to apply. Select CABLE Output as your app's microphone, then enable Mic on the Beam.");
            if mic {
                ui.label("If VB-CABLE is missing, the mic stays off. To avoid echo, all-app capture excludes the Streamer and apps it launches.");
            }
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use egui::{pos2, vec2, Event, Pos2, Rect};
    use std::collections::HashMap;

    fn render(ctx: &egui::Context, app: &mut Dashboard, events: Vec<Event>) -> HashMap<String, Pos2> {
        let screen = Rect::from_min_size(Pos2::ZERO, vec2(510., 380.));
        let input = egui::RawInput {
            screen_rect: Some(screen),
            events,
            ..Default::default()
        };
        let frame = ctx.run(input, |ctx| app.page(ctx));
        let mut visible = HashMap::new();
        for item in frame.shapes {
            if let egui::Shape::Text(text) = item.shape {
                let center = text.pos + text.galley.size() * 0.5;
                if item.clip_rect.contains(center) && screen.contains(center) {
                    visible.insert(text.galley.text().to_owned(), center);
                }
            }
        }
        visible
    }

    #[test]
    fn mode_switch_and_scroll_reach_the_real_controls() {
        let ctx = egui::Context::default();
        alvr_gui_common::theme::set_theme(&ctx);
        let (send, receive) = mpsc::channel();
        let mut app = Dashboard::with_channels(mpsc::channel().1, send);
        app.values = json!(alvr_session::session_settings_default());
        app.values["video"]["bitrate"]["mode"]["variant"] = json!("ConstantMbps");
        app.values["video"]["adapter_index"] = json!(0);
        app.forced_encoder = false;
        app.encoder = EncoderSettings {
            backend: "native".into(),
            ..Default::default()
        };
        app.saved_encoder = app.encoder.clone();
        app.rate = 60;
        app.size = (1920, 1088);
        app.summary = Some((
            std::time::Instant::now(),
            alvr_events::StatisticsSummary {
                beam_video_mbps: Some([19., 2.]),
                beam_depth_size: [576, 327],
                beam_gpu_us: Some([1000; 5]),
                ..Default::default()
            },
        ));
        render(&ctx, &mut app, vec![]);
        let mut labels = render(&ctx, &mut app, vec![]);
        assert!(labels.contains_key("Image bitrate"));
        for (button, variant) in [("Adaptive", "Adaptive"), ("Constant", "ConstantMbps")] {
            let pos = labels[button];
            let click = |pressed| Event::PointerButton {
                pos,
                button: egui::PointerButton::Primary,
                pressed,
                modifiers: Default::default(),
            };
            render(&ctx, &mut app, vec![Event::PointerMoved(pos), click(true)]);
            render(&ctx, &mut app, vec![click(false)]);
            let ServerRequest::SetValues(changes) = receive.try_recv().unwrap() else {
                panic!()
            };
            assert_eq!(changes.len(), 1);
            assert_eq!(
                json!(changes[0].path),
                json!(parse_path("session_settings.video.bitrate.mode.variant"))
            );
            assert_eq!(changes[0].value, json!(variant));
            labels = render(&ctx, &mut app, vec![]);
            assert_eq!(
                labels.contains_key("Adaptive limits and latency"),
                button == "Adaptive",
                "Visible controls: {:?}",
                labels.keys()
            );
            assert_eq!(labels.contains_key("Image bitrate"), button == "Constant");
        }
        let header = labels["Video"];
        let mut reached = false;
        for _ in 0..30 {
            labels = render(
                &ctx,
                &mut app,
                vec![
                    Event::PointerMoved(pos2(120., 220.)),
                    Event::MouseWheel {
                        unit: egui::MouseWheelUnit::Point,
                        delta: vec2(0., -80.),
                        modifiers: Default::default(),
                    },
                ],
            );
            assert_eq!(labels["Video"], header);
            reached |= labels.contains_key("Use device resolution");
        }
        assert!(reached && !labels.contains_key("Constant"));
        assert!(receive.try_recv().is_err());
    }
}

fn main() -> eframe::Result {
    eframe::run_native(
        "ALVR Dashboard - Beam Direct",
        eframe::NativeOptions {
            viewport: egui::ViewportBuilder::default()
                .with_inner_size([960.0, 680.0])
                .with_min_inner_size([440., 300.]),
            ..Default::default()
        },
        Box::new(|cc| Ok(Box::new(Dashboard::new(&cc.egui_ctx)))),
    )
}
