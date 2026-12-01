// SPDX-License-Identifier: GPL-3.0-or-later
//! TOTP conversions between the core spec and the wire DTO.

use super::*;

pub(crate) fn algorithm_name(algorithm: CoreTotpAlgorithm) -> &'static str {
    match algorithm {
        CoreTotpAlgorithm::Sha1 => "SHA1",
        CoreTotpAlgorithm::Sha256 => "SHA256",
        CoreTotpAlgorithm::Sha512 => "SHA512",
    }
}

pub(crate) fn core_totp_to_dto(spec: &totp_fields::TotpSpec) -> DtoTotpConfig {
    let config = &spec.config;
    DtoTotpConfig {
        secret_base32: base32_encode(&config.secret),
        issuer: spec.issuer.clone(),
        account: spec.account.clone(),
        algorithm: match config.algorithm {
            CoreTotpAlgorithm::Sha1 => DtoTotpAlgorithm::Sha1,
            CoreTotpAlgorithm::Sha256 => DtoTotpAlgorithm::Sha256,
            CoreTotpAlgorithm::Sha512 => DtoTotpAlgorithm::Sha512,
        },
        digits: config.digits,
        period: config.period,
        encoder: match config.encoder {
            CoreTotpEncoder::Totp => DtoTotpEncoder::Totp,
            CoreTotpEncoder::Steam => DtoTotpEncoder::Steam,
        },
        counter: None,
    }
}

pub(crate) fn dto_to_totp_spec(value: &Value) -> Result<totp_fields::TotpSpec, FfiError> {
    let secret = value
        .get("secret_base32")
        .and_then(Value::as_str)
        .ok_or_else(|| FfiError::invalid("secret_base32 is required"))?;
    let secret_bytes =
        base32_decode(secret).map_err(|error| FfiError::invalid(error.to_string()))?;
    let algorithm = match value
        .get("algorithm")
        .and_then(Value::as_str)
        .unwrap_or("SHA1")
    {
        "SHA256" => CoreTotpAlgorithm::Sha256,
        "SHA512" => CoreTotpAlgorithm::Sha512,
        _ => CoreTotpAlgorithm::Sha1,
    };
    let encoder = match value
        .get("encoder")
        .and_then(Value::as_str)
        .unwrap_or("totp")
    {
        "steam" => CoreTotpEncoder::Steam,
        _ => CoreTotpEncoder::Totp,
    };
    let config = CoreTotpConfig {
        secret: secret_bytes,
        algorithm,
        digits: value
            .get("digits")
            .and_then(Value::as_u64)
            .unwrap_or(6)
            .clamp(1, 10) as u32,
        period: value
            .get("period")
            .and_then(Value::as_u64)
            .unwrap_or(30)
            .clamp(1, 3_600) as u32,
        encoder,
    };
    Ok(totp_fields::TotpSpec {
        config,
        issuer: value
            .get("issuer")
            .and_then(Value::as_str)
            .map(str::to_string),
        account: value
            .get("account")
            .and_then(Value::as_str)
            .map(str::to_string),
    })
}
