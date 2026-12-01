// SPDX-License-Identifier: GPL-3.0-or-later
//! The outer header: ciphers, compression and KDF settings.

use super::*;

/// Outer KDBX cipher. Preserved from the source file so a save does not
/// silently switch algorithms.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum OuterCipher {
    Aes128,
    Aes256,
    Twofish,
    ChaCha20,
}

/// Outer KDBX compression.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum OuterCompression {
    None,
    Gzip,
}

/// Argon2 variant used by the source file.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Argon2Kind {
    D,
    Id,
}

/// Key-derivation settings read from the source file.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum KdfSettings {
    Aes {
        rounds: u64,
    },
    Argon2 {
        kind: Argon2Kind,
        iterations: u32,
        memory_kib: u32,
        parallelism: u32,
        version: u32,
    },
}

impl KdfSettings {
    /// Upper bounds mirrored from the reader (`kdbx::reader`): this backend must
    /// never write a file its own reader would refuse to open.
    pub const MAX_AES_ROUNDS: u64 = 10_000_000;
    pub const MAX_ARGON2_MEMORY_KIB: u32 = 2 * 1024 * 1024;
    pub const MAX_ARGON2_ITERATIONS: u32 = 64;
    pub const MAX_ARGON2_PARALLELISM: u32 = 16;
    pub const MAX_ARGON2_WORK_MIB_ITERATIONS: u64 = 6_144;

    /// Reject configurations the reader would classify as extreme.
    ///
    /// The same checks run before every write, so a value that reaches the
    /// writer through any path (preset, custom input, merge) cannot produce an
    /// unreadable database.
    pub fn validate(&self) -> Result<(), KdfError> {
        match *self {
            Self::Aes { rounds } => {
                if rounds == 0 || rounds > Self::MAX_AES_ROUNDS {
                    return Err(KdfError::AesRounds { rounds });
                }
                Ok(())
            }
            Self::Argon2 {
                iterations,
                memory_kib,
                parallelism,
                ..
            } => {
                if parallelism == 0 || parallelism > Self::MAX_ARGON2_PARALLELISM {
                    return Err(KdfError::Argon2Parallelism { parallelism });
                }
                let minimum_kib = 8u32.saturating_mul(parallelism);
                if memory_kib < minimum_kib {
                    return Err(KdfError::Argon2MemoryTooSmall {
                        memory_kib,
                        parallelism,
                    });
                }
                if memory_kib > Self::MAX_ARGON2_MEMORY_KIB {
                    return Err(KdfError::Argon2Memory { memory_kib });
                }
                if iterations == 0 || iterations > Self::MAX_ARGON2_ITERATIONS {
                    return Err(KdfError::Argon2Iterations { iterations });
                }
                let work = u64::from(memory_kib / 1024) * u64::from(iterations);
                if work > Self::MAX_ARGON2_WORK_MIB_ITERATIONS {
                    return Err(KdfError::Argon2Work {
                        mib_iterations: work,
                    });
                }
                Ok(())
            }
        }
    }

    /// Argon2 at or below 64 MiB is the level mobile clients open; AES-KDF needs
    /// no extra memory at all. Above 64 MiB the database is desktop-only.
    ///
    /// This is a fact about other clients, not a recommendation: the app shows
    /// it as the "compatibility" column and never changes the file on its own.
    pub fn is_mobile_safe(&self) -> bool {
        match *self {
            Self::Aes { .. } => true,
            Self::Argon2 { memory_kib, .. } => memory_kib <= 64 * 1024,
        }
    }
}

/// Why a KDF configuration was rejected.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum KdfError {
    /// AES-KDF round count outside `1..=MAX_AES_ROUNDS`.
    AesRounds { rounds: u64 },
    /// Argon2 memory above the reader's limit.
    Argon2Memory { memory_kib: u32 },
    /// Argon2 memory below the 8 KiB per lane minimum.
    Argon2MemoryTooSmall { memory_kib: u32, parallelism: u32 },
    /// Argon2 iteration count outside `1..=MAX_ARGON2_ITERATIONS`.
    Argon2Iterations { iterations: u32 },
    /// Argon2 lane count outside `1..=MAX_ARGON2_PARALLELISM`.
    Argon2Parallelism { parallelism: u32 },
    /// Argon2 `memory (MiB) x iterations` above the work limit.
    Argon2Work { mib_iterations: u64 },
}

impl fmt::Display for KdfError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match *self {
            Self::AesRounds { rounds } => write!(
                f,
                "AES-KDF round count {rounds} is outside 1..={}",
                KdfSettings::MAX_AES_ROUNDS
            ),
            Self::Argon2Memory { memory_kib } => write!(
                f,
                "Argon2 memory {memory_kib} KiB is above the {} KiB limit",
                KdfSettings::MAX_ARGON2_MEMORY_KIB
            ),
            Self::Argon2MemoryTooSmall {
                memory_kib,
                parallelism,
            } => write!(
                f,
                "Argon2 memory {memory_kib} KiB is below the 8 KiB x {parallelism} lanes minimum"
            ),
            Self::Argon2Iterations { iterations } => write!(
                f,
                "Argon2 iteration count {iterations} is outside 1..={}",
                KdfSettings::MAX_ARGON2_ITERATIONS
            ),
            Self::Argon2Parallelism { parallelism } => write!(
                f,
                "Argon2 parallelism {parallelism} is outside 1..={}",
                KdfSettings::MAX_ARGON2_PARALLELISM
            ),
            Self::Argon2Work { mib_iterations } => write!(
                f,
                "Argon2 work {mib_iterations} MiB x iterations is above the {} limit",
                KdfSettings::MAX_ARGON2_WORK_MIB_ITERATIONS
            ),
        }
    }
}

impl std::error::Error for KdfError {}

/// Named KDF profiles offered to users.
///
/// Every variant mirrors an external baseline or a plainly named strength tier;
/// none of them encodes a preference of this project. The UI renders the four
/// presets with two columns only (strength, compatibility) and never decides
/// for the user which one to keep.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum KdfPreset {
    /// AES-KDF 600 000 rounds, the KeePass 2.x default.
    KeepassClassic,
    /// Argon2id 64 MiB / 3 / 2, the KeePassXC default order of magnitude.
    KeepassXc,
    /// Argon2id 128 MiB / 6 / 4, for desktop-only use.
    Desktop,
    /// Argon2id 256 MiB / 8 / 4, for desktop-only use.
    Strong,
}

impl KdfPreset {
    /// Every preset, in the order the UI offers them.
    pub const ALL: [Self; 4] = [
        Self::KeepassClassic,
        Self::KeepassXc,
        Self::Desktop,
        Self::Strong,
    ];

    /// The settings this preset writes.
    pub fn settings(self) -> KdfSettings {
        match self {
            Self::KeepassClassic => KdfSettings::Aes { rounds: 600_000 },
            Self::KeepassXc => KdfSettings::Argon2 {
                kind: Argon2Kind::Id,
                iterations: 3,
                memory_kib: 64 * 1024,
                parallelism: 2,
                version: 0x13,
            },
            Self::Desktop => KdfSettings::Argon2 {
                kind: Argon2Kind::Id,
                iterations: 6,
                memory_kib: 128 * 1024,
                parallelism: 4,
                version: 0x13,
            },
            Self::Strong => KdfSettings::Argon2 {
                kind: Argon2Kind::Id,
                iterations: 8,
                memory_kib: 256 * 1024,
                parallelism: 4,
                version: 0x13,
            },
        }
    }
}

/// KDBX4 outer header settings that must survive a save. Keeping these avoids
/// the old behaviour where every save rewrote a 4.1 file as 4.0 and replaced
/// the user's KDF (for example AES-KDF) with the writer's Argon2id default.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct OuterHeader {
    pub version: String,
    pub cipher: OuterCipher,
    pub compression: OuterCompression,
    pub kdf: Option<KdfSettings>,
    pub public_custom_data: Option<Vec<u8>>,
}

impl OuterHeader {
    /// Header settings used when the model has none yet: a database this app
    /// creates, or a KDBX 3.1 source that is upgraded to 4.0 on save.
    pub fn for_new_database() -> Self {
        Self {
            version: "4.0".to_string(),
            cipher: OuterCipher::Aes256,
            compression: OuterCompression::Gzip,
            kdf: None,
            public_custom_data: None,
        }
    }
}
