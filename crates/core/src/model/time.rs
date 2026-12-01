// SPDX-License-Identifier: GPL-3.0-or-later
//! KDBX timestamps and the XML date conversions.

use super::*;

/// KDBX times block. Strings keep the original XML date-time text so a rewrite
/// is byte-faithful; helpers convert to Unix seconds for DTOs.
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Times {
    /// `CreationTime`.
    pub creation: String,
    /// `LastModificationTime` — determines newness in merge.
    pub last_modification: String,
    /// `LastAccessTime`.
    pub last_access: String,
    /// `ExpiryTime` (only meaningful when `expires`).
    pub expiry: String,
    /// `Expires` flag.
    pub expires: bool,
    /// `UsageCount`.
    pub usage_count: u64,
    /// `LocationChanged` — determines latest location after a move.
    pub location_changed: String,
    /// Unknown child elements.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

impl Times {
    /// Parsed `CreationTime` as Unix seconds.
    pub fn created_unix(&self) -> Option<i64> {
        xml_datetime_to_unix(&self.creation)
    }

    /// Parsed `LastModificationTime` as Unix seconds.
    pub fn modified_unix(&self) -> Option<i64> {
        xml_datetime_to_unix(&self.last_modification)
    }

    /// Parsed `LastAccessTime` as Unix seconds.
    pub fn accessed_unix(&self) -> Option<i64> {
        xml_datetime_to_unix(&self.last_access)
    }

    /// Parsed `ExpiryTime` as Unix seconds when `expires` is set.
    pub fn expires_unix(&self) -> Option<i64> {
        if self.expires {
            xml_datetime_to_unix(&self.expiry)
        } else {
            None
        }
    }
}

/// Parse the KDBX UTC date-time format (`YYYY-MM-DDTHH:MM:SS[.fraction]Z`).
///
/// Returns `None` for formats this minimal parser does not understand; callers
/// keep the raw string in that case.
pub fn xml_datetime_to_unix(value: &str) -> Option<i64> {
    let bytes = value.as_bytes();
    if bytes.len() < 20 || bytes[4] != b'-' || bytes[7] != b'-' || bytes[10] != b'T' {
        return None;
    }
    if bytes[13] != b':' || bytes[16] != b':' {
        return None;
    }
    let year = value.get(0..4)?.parse::<i64>().ok()?;
    let month = value.get(5..7)?.parse::<u32>().ok()?;
    let day = value.get(8..10)?.parse::<u32>().ok()?;
    let hour = value.get(11..13)?.parse::<i64>().ok()?;
    let minute = value.get(14..16)?.parse::<i64>().ok()?;
    let second = value.get(17..19)?.parse::<i64>().ok()?;
    if !value.ends_with('Z') {
        return None;
    }
    if !(1..=12).contains(&month) || !(1..=31).contains(&day) {
        return None;
    }
    let days = days_from_civil(year, month, day);
    Some(days * 86_400 + hour * 3_600 + minute * 60 + second)
}

pub(crate) fn days_from_civil(year: i64, month: u32, day: u32) -> i64 {
    let year = year - i64::from(month <= 2);
    let era = if year >= 0 { year } else { year - 399 } / 400;
    let year_of_era = year - era * 400;
    let month = month as i64;
    let day_of_year = (153 * (month + if month > 2 { -3 } else { 9 }) + 2) / 5 + day as i64 - 1;
    let day_of_era = year_of_era * 365 + year_of_era / 4 - year_of_era / 100 + day_of_year;
    era * 146_097 + day_of_era - 719_468
}

/// Format Unix seconds as the KDBX UTC date-time string
/// (`YYYY-MM-DDTHH:MM:SSZ`).
///
/// The platform layer supplies the clock; this function is pure.
pub fn xml_datetime_from_unix(seconds: i64) -> String {
    let days = seconds.div_euclid(86_400);
    let second_of_day = seconds.rem_euclid(86_400);
    let (year, month, day) = civil_from_days(days);
    let hour = second_of_day / 3_600;
    let minute = (second_of_day % 3_600) / 60;
    let second = second_of_day % 60;
    format!("{year:04}-{month:02}-{day:02}T{hour:02}:{minute:02}:{second:02}Z")
}

pub(crate) fn civil_from_days(days: i64) -> (i64, u32, u32) {
    let z = days + 719_468;
    let era = if z >= 0 { z } else { z - 146_096 } / 146_097;
    let day_of_era = z - era * 146_097;
    let year_of_era =
        (day_of_era - day_of_era / 1_460 + day_of_era / 36_524 - day_of_era / 146_096) / 365;
    let year = year_of_era + era * 400;
    let day_of_year = day_of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let month_prime = (5 * day_of_year + 2) / 153;
    let day = day_of_year - (153 * month_prime + 2) / 5 + 1;
    let month = month_prime + if month_prime < 10 { 3 } else { -9 };
    let year = year + i64::from(month <= 2);
    (year, month as u32, day as u32)
}
