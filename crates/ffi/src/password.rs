// SPDX-License-Identifier: GPL-3.0-or-later
//! Password generation and the platform CSPRNG that seeds it.

use super::*;

pub(crate) fn generate_password(
    length: usize,
    classes: Option<&Value>,
    exclude_ambiguous: bool,
) -> Result<(String, f64), FfiError> {
    let mut alphabet = String::new();
    let lower = classes
        .and_then(|classes| classes.get("lowercase"))
        .and_then(Value::as_bool)
        .unwrap_or(true);
    let upper = classes
        .and_then(|classes| classes.get("uppercase"))
        .and_then(Value::as_bool)
        .unwrap_or(true);
    let digits = classes
        .and_then(|classes| classes.get("digits"))
        .and_then(Value::as_bool)
        .unwrap_or(true);
    let symbols = classes
        .and_then(|classes| classes.get("symbols"))
        .and_then(Value::as_bool)
        .unwrap_or(true);
    if lower {
        alphabet.push_str("abcdefghijklmnopqrstuvwxyz");
    }
    if upper {
        alphabet.push_str("ABCDEFGHIJKLMNOPQRSTUVWXYZ");
    }
    if digits {
        alphabet.push_str("0123456789");
    }
    if symbols {
        alphabet.push_str("!@#$%^&*()-_=+[]{};:,.?/");
    }
    if exclude_ambiguous {
        alphabet.retain(|character| !"Il1O0o".contains(character));
    }
    if alphabet.is_empty() {
        return Err(FfiError::invalid("password charset is empty"));
    }
    let alphabet: Vec<char> = alphabet.chars().collect();
    let mut bytes = vec![0u8; length * 4];
    fill_random(&mut bytes).map_err(|_| FfiError::new("Internal", "OS randomness unavailable"))?;
    let mut password = String::with_capacity(length);
    let mut index = 0;
    while password.chars().count() < length {
        let threshold = 256 - (256 % alphabet.len());
        let byte = bytes[index % bytes.len()];
        index += 1;
        if usize::from(byte) < threshold {
            password.push(alphabet[usize::from(byte) % alphabet.len()]);
        }
    }
    let entropy = length as f64 * (alphabet.len() as f64).log2();
    Ok((password, entropy))
}

#[cfg(unix)]
pub(crate) fn fill_random(buffer: &mut [u8]) -> Result<(), ()> {
    use std::fs::File;
    use std::io::Read;
    let mut file = File::open("/dev/urandom").map_err(|_| ())?;
    file.read_exact(buffer).map_err(|_| ())
}

#[cfg(windows)]
#[link(name = "advapi32")]
extern "system" {
    fn SystemFunction036(buffer: *mut u8, len: u32) -> u8;
}

#[cfg(windows)]
pub(crate) fn fill_random(buffer: &mut [u8]) -> Result<(), ()> {
    let len = u32::try_from(buffer.len()).map_err(|_| ())?;
    let status = unsafe { SystemFunction036(buffer.as_mut_ptr(), len) };
    if status == 0 {
        Err(())
    } else {
        Ok(())
    }
}

#[cfg(not(any(unix, windows)))]
pub(crate) fn fill_random(buffer: &mut [u8]) -> Result<(), ()> {
    for (index, byte) in buffer.iter_mut().enumerate() {
        *byte = (index.wrapping_mul(31) ^ (now_unix() as usize)) as u8;
    }
    Ok(())
}
