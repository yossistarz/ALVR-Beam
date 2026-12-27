//! Optional H.264 user_data_unregistered SEI. The ALVR packet timestamp
//! identifies the rendered pose, the decoded image and both depth grids.
#![allow(dead_code)]
use std::collections::VecDeque;

const ID: &[u8; 16] = b"ALVRBeamDepthV02";
pub const ON: &[u8] = b"ALVRBeamDepthV02\x01";
pub const OFF: &[u8] = b"ALVRBeamDepthV02\x00";
pub const GPU: &[u8] = b"ALVRBeamGPU01";

pub fn gpu_sample(packet: &[u8]) -> Option<[u32; 5]> {
    let bytes = packet.strip_prefix(GPU)?;
    if bytes.len() != 20 {
        return None;
    }
    let mut sample = [0; 5];
    for (value, word) in sample.iter_mut().zip(bytes.chunks_exact(4)) {
        *value = u32::from_le_bytes(word.try_into().ok()?);
        if *value > 1_000_000 {
            return None;
        }
    }
    Some(sample)
}
const PREFIX: &[u8] = &[0, 0, 0, 1, 6, 5];
const MAX_PAYLOAD: usize = 512 * 1024;

// The encoder controls the colour rate. Depth has no inter-frame prediction:
// adjust its sampled area from the actual escaped SEI bytes, not raw grid size.
#[derive(Default)]
pub struct Budget {
    bytes_per_frame: f32,
    scale: u32,
    ceiling: u32,
    bytes: usize,
    count: u32,
}

impl Budget {
    pub fn percent(&mut self, ceiling: u32, mbps: f32, hz: f32) -> u32 {
        let ceiling = ceiling.clamp(5, 100);
        let bytes = mbps.clamp(0.1, 100.) * 1e6 / (8. * hz.clamp(1., 240.));
        if self.ceiling != ceiling || self.bytes_per_frame != bytes {
            if self.ceiling != ceiling {
                self.scale = ceiling;
            }
            self.ceiling = ceiling;
            self.bytes_per_frame = bytes;
            self.bytes = 0;
            self.count = 0;
        }
        self.scale
    }

    pub fn observe(&mut self, size: usize) {
        if self.bytes_per_frame <= 0. || self.scale == 0 {
            return;
        }
        self.bytes += size;
        self.count += 1;
        let ratio = self.bytes as f32 / (self.count as f32 * self.bytes_per_frame);
        // React quickly to sustained excess. Grow more slowly so small changes
        // around the target do not continually reallocate the client texture.
        if self.count >= 6 && ratio > 1.0 {
            self.scale = ((self.scale as f32 * (0.92 / ratio).sqrt()) as u32).max(5);
        } else if self.count >= 30 {
            if ratio < 0.75 {
                let affordable = (self.scale as f32 * (0.9 / ratio.max(0.01)).sqrt()) as u32;
                self.scale = affordable
                    .clamp(self.scale + 1, self.scale + 20)
                    .min(self.ceiling);
            }
        } else {
            return;
        }
        self.bytes = 0;
        self.count = 0;
    }
}

pub struct Grid {
    pub width: u16, // per eye
    pub height: u16,
    pub pixels: Vec<u8>,
}

pub fn size(width: u16, height: u16) -> Option<usize> {
    if !(1..=1920).contains(&width) || !(1..=2160).contains(&height) {
        return None;
    }
    Some(2 * width as usize * height as usize)
}

#[derive(Default)]
pub struct Frames(VecDeque<(u64, Grid)>);

impl Frames {
    pub fn put(&mut self, stamp: u64, grid: Option<Grid>) {
        self.0.retain(|(t, _)| *t != stamp);
        if let Some(grid) = grid {
            if stamp == 0 || size(grid.width, grid.height) != Some(grid.pixels.len()) {
                return;
            }
            while self.0.len() >= 16
                || self.0.iter().map(|(_, g)| g.pixels.len()).sum::<usize>() + grid.pixels.len()
                    > 32 * 1024 * 1024
            {
                self.0.pop_front();
            }
            self.0.push_back((stamp, grid));
        }
    }

    pub fn take(&mut self, stamp: u64) -> Option<Grid> {
        let pos = self.0.iter().position(|(t, _)| *t == stamp)?;
        self.0.remove(pos).map(|(_, bytes)| bytes)
    }
}

// Deflate long constant-depth runs rather than millions of window pixels.
fn compress(pixels: &[u8]) -> Vec<u8> {
    let mut runs = Vec::with_capacity(16384);
    let mut rest = pixels;
    while let Some(&value) = rest.first() {
        let n = rest.iter().take(65535).take_while(|&&v| v == value).count();
        runs.extend((n as u16).to_le_bytes());
        runs.push(value);
        if runs.len() >= pixels.len().min(MAX_PAYLOAD) {
            return miniz_oxide::deflate::compress_to_vec_zlib(pixels, 1);
        }
        rest = &rest[n..];
    }
    // Zero cannot be a zlib header.
    let mut encoded = vec![0];
    encoded.extend(miniz_oxide::deflate::compress_to_vec_zlib(&runs, 1));
    encoded
}

fn decompress(data: &[u8], len: usize) -> Option<Vec<u8>> {
    use miniz_oxide::inflate::decompress_to_vec_zlib_with_limit as inflate;
    if data.first() != Some(&0) {
        return inflate(data, len).ok().filter(|bytes| bytes.len() == len);
    }
    let runs = inflate(&data[1..], len.min(MAX_PAYLOAD)).ok()?;
    if runs.len() % 3 != 0 {
        return None;
    }
    let mut pixels = Vec::with_capacity(len);
    for run in runs.chunks_exact(3) {
        let n = u16::from_le_bytes([run[0], run[1]]) as usize;
        if n == 0 || pixels.len() + n > len {
            return None;
        }
        pixels.resize(pixels.len() + n, run[2]);
    }
    (pixels.len() == len).then_some(pixels)
}

// Independent lossless frames: loss of one H.264 packet cannot poison the next map.
pub fn insert(video: Vec<u8>, depth: &Grid) -> Vec<u8> {
    if size(depth.width, depth.height) != Some(depth.pixels.len())
        || !depth.pixels.iter().any(|&x| x != 0)
    {
        return video;
    }
    // Leave any AUD, SPS, PPS and encoder SEI in their original order.
    let Some(mut at) = video
        .windows(4)
        .position(|w| w[..3] == [0, 0, 1] && matches!(w[3] & 31, 1 | 5))
    else {
        return video;
    };
    if at > 0 && video[at - 1] == 0 {
        at -= 1;
    }
    let compressed = compress(&depth.pixels);
    let size = ID.len() + 4 + compressed.len();
    if size > MAX_PAYLOAD {
        return video;
    }
    let mut out = Vec::with_capacity(video.len() + size + 64);
    out.extend_from_slice(&video[..at]);
    out.extend_from_slice(PREFIX);
    out.extend(std::iter::repeat_n(255, size / 255));
    out.push((size % 255) as u8);
    out.extend_from_slice(ID);
    // SEI length counts unescaped bytes, Annex B NALs require emulation prevention.
    let mut zeros = 0;
    for byte in depth
        .width
        .to_be_bytes()
        .into_iter()
        .chain(depth.height.to_be_bytes())
        .chain(compressed)
    {
        if zeros == 2 && byte <= 3 {
            out.push(3);
            zeros = 0;
        }
        out.push(byte);
        zeros = if byte == 0 { zeros + 1 } else { 0 };
    }
    out.push(0x80);
    out.extend_from_slice(&video[at..]);
    out
}

fn unpack(payload: &[u8]) -> Option<Grid> {
    let header = payload.get(..4)?;
    let width = u16::from_be_bytes([header[0], header[1]]);
    let height = u16::from_be_bytes([header[2], header[3]]);
    let len = size(width, height)?;
    let pixels = decompress(&payload[4..], len)?;
    (pixels.len() == len).then_some(Grid {
        width,
        height,
        pixels,
    })
}

// Only inspect pre-slice NALs. A foreign or incomplete SEI is never interpreted
// as geometry. Remove our metadata before submitting video to MediaCodec.
pub fn extract(video: &[u8]) -> Option<(std::ops::Range<usize>, Option<Grid>)> {
    for (at, w) in video.windows(4).enumerate() {
        if w[..3] != [0, 0, 1] {
            continue;
        }
        if matches!(w[3] & 31, 1 | 5) {
            break;
        }
        if at == 0 || !video[at - 1..].starts_with(PREFIX) {
            continue;
        }
        let mut cursor = at - 1 + PREFIX.len();
        let mut size = 0;
        loop {
            let byte = *video.get(cursor)?;
            cursor += 1;
            size += byte as usize;
            if size > MAX_PAYLOAD {
                return None;
            }
            if byte != 255 {
                break;
            }
        }
        if size < ID.len() + 4 || !video[cursor..].starts_with(ID) {
            continue;
        }
        let mut end = cursor + ID.len();
        let mut payload = Vec::with_capacity(size - ID.len());
        let mut zeros = 0;
        while payload.len() < size - ID.len() {
            let byte = *video.get(end)?;
            end += 1;
            if zeros == 2 && byte <= 3 {
                if byte != 3 || *video.get(end)? > 3 {
                    return None;
                }
                zeros = 0;
                continue;
            }
            payload.push(byte);
            zeros = if byte == 0 { zeros + 1 } else { 0 };
        }
        if video.get(end) != Some(&0x80)
            || !video
                .get(end + 1..)
                .is_some_and(|tail| tail.starts_with(&[0, 0, 1]) || tail.starts_with(&[0, 0, 0, 1]))
        {
            return None;
        }
        return Some((at - 1..end + 1, unpack(&payload)));
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn gpu_samples_are_versioned_and_bounded() {
        let mut data = GPU.to_vec();
        for us in [50u32, 0, 1430, 2000, 16120] {
            data.extend(us.to_le_bytes());
        }
        assert_eq!(gpu_sample(&data), Some([50, 0, 1430, 2000, 16120]));
        assert!(gpu_sample(ON).is_none());
        assert!(gpu_sample(&data[..data.len() - 1]).is_none());
        *data.last_mut().unwrap() = 255;
        assert!(gpu_sample(&data).is_none());
    }

    #[test]
    fn independent_budget_downscales_recovers_and_respects_slider() {
        let mut budget = Budget::default();
        assert_eq!(budget.percent(100, 10., 60.), 100);
        budget.observe(60000);
        for _ in 0..5 {
            budget.observe(10000);
        }
        assert_eq!(budget.percent(100, 10., 60.), 100);
        for _ in 0..10 {
            budget.observe(60000);
        }
        let reduced = budget.percent(100, 10., 60.);
        assert!(reduced < 100 && reduced >= 5);
        for _ in 0..60 {
            budget.observe(1000);
        }
        assert!(budget.percent(100, 10., 60.) > reduced);
        assert_eq!(budget.percent(37, 10., 60.), 37);
        for _ in 0..60 {
            budget.observe(1000);
        }
        assert_eq!(budget.percent(37, 10., 60.), 37);
        budget.percent(37, 1., 60.);
        for _ in 0..6 {
            budget.observe(5000);
        }
        assert!(budget.percent(37, 1., 60.) < 37);
    }

    fn grid(width: u16, height: u16, value: u8) -> Grid {
        Grid {
            width,
            height,
            pixels: vec![value; size(width, height).unwrap()],
        }
    }

    #[test]
    fn round_trip_preserves_access_unit_and_eye_order() {
        let original = vec![
            0, 0, 0, 1, 9, 16, 0, 0, 1, 6, 5, 1, 7, 128, 0, 0, 0, 1, 0x65, 33,
        ];
        for (w, h) in [(96, 54), (711, 403), (960, 544), (1920, 1088)] {
            let mut map = grid(w, h, 0);
            for row in map.pixels.chunks_exact_mut(2 * w as usize) {
                row[1] = 64;
                row[w as usize..].fill(32);
            }
            let mut packet = insert(original.clone(), &map);
            let (range, decoded) = extract(&packet).unwrap();
            let decoded = decoded.unwrap();
            assert_eq!((decoded.width, decoded.height), (w, h));
            assert_eq!(decoded.pixels, map.pixels);
            assert!(!packet[range.start + 4..range.end]
                .windows(3)
                .any(|w| w == [0, 0, 1]));
            packet.drain(range);
            assert_eq!(packet, original);
        }
        assert!(extract(&original).is_none());
    }

    #[test]
    fn malformed_or_truncated_maps_never_supply_partial_depth() {
        let mut packet = insert(vec![0, 0, 1, 0x41, 0x80], &grid(192, 54, 32));
        let (range, _) = extract(&packet).unwrap();
        for end in 0..range.end {
            assert!(extract(&packet[..end]).is_none());
        }
        packet[range.end - 2] ^= 64;
        assert!(extract(&packet).unwrap().1.is_none());
        assert!(unpack(&[2, 0, 1]).is_none());
        assert!(unpack(&[1, 1]).is_none());
        assert!(size(1921, 1088).is_none());
        assert!(size(960, 0).is_none());
        let mut short = vec![0, 1, 0, 1];
        short.extend(miniz_oxide::deflate::compress_to_vec_zlib(&[42; 512], 1));
        assert!(unpack(&short).is_none());
        let mut overflow = vec![0];
        overflow.extend(miniz_oxide::deflate::compress_to_vec_zlib(
            &[255, 255, 32],
            1,
        ));
        assert!(decompress(&overflow, 32).is_none());
        let varying: Vec<_> = (0..4096).map(|v| (v % 254) as u8).collect();
        assert_eq!(
            decompress(&compress(&varying), varying.len()).unwrap(),
            varying
        );
    }

    #[test]
    fn drops_reordering_and_timestamp_reuse_never_borrow_depth() {
        let mut frames = Frames::default();
        for stamp in 1..=20 {
            frames.put(stamp, Some(grid(96, 54, stamp as u8)));
        }
        assert!(frames.take(1).is_none());
        assert_eq!(frames.take(20).unwrap().pixels[0], 20);
        assert!(frames.take(20).is_none());
        frames.put(18, None);
        assert!(frames.take(18).is_none());
        assert_eq!(frames.take(19).unwrap().pixels[0], 19);
    }
}
