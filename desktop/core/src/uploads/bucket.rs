use std::sync::{Arc, Mutex};
use std::time::Duration;

use chrono::{DateTime, Utc};

use crate::platform::Clock;

struct Bucket {
    bytes_per_second: Option<u64>,
    tokens: f64,
    last: DateTime<Utc>,
}

/// The upload speed limit: a token bucket refilled at the limit, holding at most a second's worth, so a read waits
/// until the bytes it took have been earned. Without a rate nothing waits.
pub struct TokenBucket {
    clock: Arc<dyn Clock>,
    bucket: Mutex<Bucket>,
}

impl TokenBucket {
    pub fn new(clock: Arc<dyn Clock>) -> Self {
        let last = clock.now();
        TokenBucket {
            clock,
            bucket: Mutex::new(Bucket {
                bytes_per_second: None,
                tokens: 0.0,
                last,
            }),
        }
    }

    /// Megabits a second as bytes a second; None (or 0) for no limit.
    pub fn from_mbps(mbps: Option<u32>) -> Option<u64> {
        mbps.filter(|&value| value > 0)
            .map(|value| u64::from(value) * 1_000_000 / 8)
    }

    fn bucket(&self) -> std::sync::MutexGuard<'_, Bucket> {
        self.bucket.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    pub fn bytes_per_second(&self) -> Option<u64> {
        self.bucket().bytes_per_second
    }

    pub fn set_rate(&self, bytes_per_second: Option<u64>) {
        let mut bucket = self.bucket();
        if bucket.bytes_per_second == bytes_per_second {
            return;
        }
        bucket.bytes_per_second = bytes_per_second.filter(|&rate| rate > 0);
        bucket.tokens = 0.0;
        bucket.last = self.clock.now();
    }

    /// Takes `bytes`, waiting first when the bucket is in debt.
    pub async fn take(&self, bytes: usize) {
        let wait = {
            let mut bucket = self.bucket();
            let Some(rate) = bucket.bytes_per_second else {
                return;
            };
            let rate = rate as f64;
            let now = self.clock.now();
            let elapsed = (now - bucket.last).to_std().unwrap_or_default().as_secs_f64();
            bucket.tokens = rate.min(bucket.tokens + elapsed * rate);
            bucket.last = now;
            bucket.tokens -= bytes as f64;
            if bucket.tokens < 0.0 {
                Duration::from_secs_f64(-bucket.tokens / rate)
            } else {
                Duration::ZERO
            }
        };

        if !wait.is_zero() {
            self.clock.sleep(wait).await;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::BoxFuture;
    use chrono::{FixedOffset, TimeZone};

    struct FakeClock {
        now: Mutex<DateTime<Utc>>,
        sleeps: Mutex<Vec<Duration>>,
    }

    impl FakeClock {
        fn new() -> Self {
            Self {
                now: Mutex::new(Utc.with_ymd_and_hms(2026, 11, 10, 12, 0, 0).unwrap()),
                sleeps: Mutex::new(Vec::new()),
            }
        }

        fn advance(&self, duration: Duration) {
            *self.now.lock().unwrap() += chrono::Duration::from_std(duration).unwrap();
        }

        fn take_sleeps(&self) -> Vec<Duration> {
            std::mem::take(&mut *self.sleeps.lock().unwrap())
        }
    }

    impl Clock for FakeClock {
        fn now(&self) -> DateTime<Utc> {
            *self.now.lock().unwrap()
        }

        fn local_offset(&self, _at: DateTime<Utc>) -> FixedOffset {
            FixedOffset::east_opt(0).unwrap()
        }

        fn sleep(&self, duration: Duration) -> BoxFuture<'static, ()> {
            self.sleeps.lock().unwrap().push(duration);
            self.advance(duration);
            Box::pin(async {})
        }
    }

    #[tokio::test]
    async fn token_bucket_throttles_caps_burst_and_resets_on_rate_change() {
        assert_eq!(TokenBucket::from_mbps(None), None);
        assert_eq!(TokenBucket::from_mbps(Some(0)), None);
        assert_eq!(TokenBucket::from_mbps(Some(8)), Some(1_000_000));

        let clock = Arc::new(FakeClock::new());
        let bucket = TokenBucket::new(clock.clone());

        // Unlimited never sleeps.
        bucket.take(10_000_000).await;
        assert!(clock.take_sleeps().is_empty());

        // 1,000 B/s: starting empty, taking 500 B sleeps 500 ms.
        bucket.set_rate(Some(1_000));
        bucket.take(500).await;
        assert_eq!(clock.take_sleeps(), vec![Duration::from_millis(500)]);

        // Idle for 10 seconds caps burst at 1 second's worth (1,000 B), so taking 1,500 B waits 500 ms.
        clock.advance(Duration::from_secs(10));
        bucket.take(1_500).await;
        assert_eq!(clock.take_sleeps(), vec![Duration::from_millis(500)]);

        // Changing the rate resets accumulated tokens and debt; setting the same rate is a no-op.
        clock.advance(Duration::from_secs(5));
        bucket.set_rate(Some(1_000)); // unchanged -> keeps 1,000 B burst
        bucket.take(1_000).await;
        assert!(clock.take_sleeps().is_empty());

        clock.advance(Duration::from_secs(5));
        bucket.set_rate(Some(2_000)); // changed -> resets tokens to 0
        bucket.take(1_000).await;
        assert_eq!(clock.take_sleeps(), vec![Duration::from_millis(500)]);

        // Clearing the rate (None or Some(0)) removes throttling.
        bucket.set_rate(Some(0));
        assert_eq!(bucket.bytes_per_second(), None);
        bucket.take(100_000).await;
        assert!(clock.take_sleeps().is_empty());
    }
}
