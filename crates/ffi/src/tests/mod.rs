// SPDX-License-Identifier: GPL-3.0-or-later
//! End-to-end checks of the C ABI through the real JSON commands.
use super::*;
use crate::abi::*;

mod entries;
mod helpers;
mod recycle;
mod surface;
mod sync_kdf;
mod totp_password;

// Re-exported so a helper can live with the topic that owns it and still be
// used by a neighbouring topic, which keeps each test file readable.
pub(crate) use entries::*;
pub(crate) use helpers::*;
pub(crate) use sync_kdf::*;
