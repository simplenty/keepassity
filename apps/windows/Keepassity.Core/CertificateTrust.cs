// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net.Security;

namespace Keepassity.Core;

/// <summary>What the shell should do about a WebDAV server certificate.</summary>
public enum CertificateTrustDecision
{
    /// <summary>The URL is not HTTPS, so no certificate is involved.</summary>
    NotHttps,
    /// <summary>A publicly trusted certificate; no prompt and no pinning.</summary>
    PubliclyTrusted,
    /// <summary>The presented fingerprint is already pinned for this endpoint.</summary>
    AlreadyTrusted,
    /// <summary>A self-signed endpoint seen for the first time; ask the user.</summary>
    PromptFirstTime,
    /// <summary>The endpoint is pinned but now presents a different certificate.</summary>
    PromptChanged,
}

/// <summary>
/// Pure certificate-trust decisions for WebDAV (SY-04: explicit per-endpoint
/// trust with a fingerprint, never a global validation bypass). The shell owns
/// the probe, the dialog and the settings write; the classification lives here
/// so it can be tested headless without a network (ADR-0035).
/// </summary>
public static class CertificateTrust
{
    /// <summary>Trust is pinned per endpoint (host and port), not per URL path,
    /// so moving a database to another path on the same server keeps the pin.</summary>
    public static string TrustKey(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            ? $"{uri.Host}:{uri.Port}"
            : url;
    }

    public static bool IsHttpsAbsolute(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
               uri.Scheme == Uri.UriSchemeHttps;
    }

    /// <summary>
    /// Classifies what to do with a probed certificate. A publicly trusted
    /// certificate never needs a prompt; a pinned endpoint whose fingerprint
    /// still matches is accepted silently; anything else is asked for, and a
    /// pinned endpoint that changed is reported as a change so the dialog can
    /// say so instead of pretending it is a first-time trust.
    /// </summary>
    public static CertificateTrustDecision Decide(
        string url,
        TlsCertificateInfo info,
        IReadOnlyDictionary<string, string> trustedCertificates)
    {
        if (!IsHttpsAbsolute(url))
        {
            return CertificateTrustDecision.NotHttps;
        }
        if (info.IsPubliclyTrusted)
        {
            return CertificateTrustDecision.PubliclyTrusted;
        }
        string key = TrustKey(url);
        if (trustedCertificates.TryGetValue(key, out string? trusted) &&
            string.Equals(trusted, info.Sha256FingerprintHex, StringComparison.Ordinal))
        {
            return CertificateTrustDecision.AlreadyTrusted;
        }
        return trustedCertificates.ContainsKey(key)
            ? CertificateTrustDecision.PromptChanged
            : CertificateTrustDecision.PromptFirstTime;
    }
}
