use std::time::{Duration, Instant};

#[derive(Debug, PartialEq)]
pub enum Request {
    Loss,
    Keyframe,
}

#[derive(Default)]
pub struct Recovery {
    ready: bool,
    requested: Option<Instant>,
}

impl Recovery {
    pub fn push(
        &mut self,
        now: Instant,
        strict: bool,
        idr: bool,
        gap: bool,
        submit: impl FnOnce() -> bool,
    ) -> Option<Request> {
        if gap {
            self.ready = false;
        }
        if idr || self.ready || !strict {
            if !submit() {
                self.ready = false;
            } else if idr {
                self.ready = true;
                self.requested = None;
            }
        }

        // VideoErrorReport already requests an IDR. Do not resend the decoder
        // configuration for every dependent frame while recovery is in flight.
        if gap && !idr {
            self.requested = Some(now);
            Some(Request::Loss)
        } else if !self.ready
            && self
                .requested
                .is_none_or(|last| now.duration_since(last) >= Duration::from_millis(150))
        {
            self.requested = Some(now);
            Some(Request::Keyframe)
        } else {
            None
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn gap_blocks_dependents_until_decoder_accepts_idr() {
        let mut r = Recovery::default();
        let t = Instant::now();
        assert_eq!(r.push(t, true, true, false, || true), None);
        assert_eq!(
            r.push(t, true, false, true, || panic!()),
            Some(Request::Loss)
        );
        assert_eq!(r.push(t, true, false, false, || panic!()), None);
        assert_eq!(r.push(t, true, true, false, || false), None);
        let retry = t + Duration::from_millis(160);
        assert_eq!(
            r.push(retry, true, false, false, || panic!()),
            Some(Request::Keyframe)
        );
        assert_eq!(r.push(retry, true, true, true, || true), None);
        let mut submitted = false;
        r.push(retry, true, false, false, || {
            submitted = true;
            true
        });
        assert!(submitted);
    }

    #[test]
    fn startup_and_saturation_are_not_network_loss() {
        let mut r = Recovery::default();
        let t = Instant::now();
        assert_eq!(
            r.push(t, true, false, false, || panic!()),
            Some(Request::Keyframe)
        );
        r.push(t, true, true, false, || true);
        assert_eq!(
            r.push(t, true, false, false, || false),
            Some(Request::Keyframe)
        );
        assert_eq!(r.push(t, true, false, false, || panic!()), None);
    }
}
