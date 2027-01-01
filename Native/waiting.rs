use std::collections::VecDeque;

// Direct prepends this unregistered H.264 SEI only to idle access units.
const CARD: &[u8] = b"\0\0\0\x01\x06\x05\x10ALVRBeamIdleV001\x80";

#[derive(Default)]
pub struct Frames(VecDeque<u64>);

impl Frames {
    pub fn strip<'a>(&mut self, stamp: u64, bytes: &'a [u8]) -> Option<&'a [u8]> {
        self.take(stamp);
        let video = bytes.strip_prefix(CARD)?;
        if !video.starts_with(&[0, 0, 1]) && !video.starts_with(&[0, 0, 0, 1]) {
            return None;
        }
        if self.0.len() == 32 {
            self.0.pop_front();
        }
        self.0.push_back(stamp);
        Some(video)
    }

    pub fn take(&mut self, stamp: u64) -> bool {
        if let Some(index) = self.0.iter().position(|t| *t == stamp) {
            self.0.remove(index);
            true
        } else {
            false
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_the_decoded_card_uses_local_follow() {
        let mut frames = Frames::default();
        let video = b"\0\0\x01\x65\x80";
        let tagged = [CARD, video].concat();
        assert_eq!(frames.strip(7, &tagged), Some(video.as_slice()));
        assert_eq!(frames.strip(8, video), None);
        assert_eq!(frames.strip(9, CARD), None);
        assert!(!frames.take(8));
        assert!(frames.take(7));
        assert!(!frames.take(7));
        frames.strip(10, &tagged);
        frames.strip(10, video);
        assert!(!frames.take(10));
    }
}
