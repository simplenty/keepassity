// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net.Security;
using Keepassity.Core;

namespace Keepassity.CoreTests;

/// <summary>
/// Headless checks for the WebDAV certificate-trust classification
/// (ADR-0035 M7-06). Uses synthetic certificate facts, so no network and no
/// real certificate are involved.
/// </summary>
internal static class CertificateTrustTests
{
    private static TlsCertificateInfo Info(string fingerprint, bool publiclyTrusted = false)
    {
        return new TlsCertificateInfo
        {
            Host = "dav.example.test",
            Port = 443,
            Subject = "CN=dav.example.test",
            Issuer = "CN=dav.example.test",
            Sha256FingerprintHex = fingerprint,
            NotAfter = DateTimeOffset.UnixEpoch.AddYears(100),
            Errors = publiclyTrusted ? SslPolicyErrors.None : SslPolicyErrors.RemoteCertificateChainErrors,
        };
    }

    public static void Run(TestCheck check)
    {
        // trust key: host and port, not the path
        check("cert trust: key is host and port",
            CertificateTrust.TrustKey("https://dav.example.test:8443/db/file.kdbx") ==
            "dav.example.test:8443",
            CertificateTrust.TrustKey("https://dav.example.test:8443/db/file.kdbx"));
        check("cert trust: default https port is explicit in the key",
            CertificateTrust.TrustKey("https://dav.example.test/db.kdbx") ==
            "dav.example.test:443");
        check("cert trust: another path on the same server keeps the key",
            CertificateTrust.TrustKey("https://dav.example.test/other.kdbx") ==
            CertificateTrust.TrustKey("https://dav.example.test/first.kdbx"));
        check("cert trust: an unparsable url is its own key",
            CertificateTrust.TrustKey("not a url") == "not a url");

        // https gating
        check("cert trust: https url recognised",
            CertificateTrust.IsHttpsAbsolute("https://dav.example.test/x"));
        check("cert trust: http url is not https",
            !CertificateTrust.IsHttpsAbsolute("http://dav.example.test/x"));
        check("cert trust: relative url is not https",
            !CertificateTrust.IsHttpsAbsolute("/x/y"));

        var empty = new Dictionary<string, string>();

        // publicly trusted needs no prompt and no pin
        check("cert trust: publicly trusted certificate is accepted",
            CertificateTrust.Decide("https://dav.example.test/x", Info("aa", true), empty) ==
            CertificateTrustDecision.PubliclyTrusted);
        check("cert trust: publicly trusted wins even when a pin exists",
            CertificateTrust.Decide("https://dav.example.test/x", Info("aa", true),
                new Dictionary<string, string> { ["dav.example.test:443"] = "bb" }) ==
            CertificateTrustDecision.PubliclyTrusted);

        // non-https short-circuits regardless of the certificate
        check("cert trust: http url never consults the certificate",
            CertificateTrust.Decide("http://dav.example.test/x", Info("aa"), empty) ==
            CertificateTrustDecision.NotHttps);

        // pinned endpoint, same fingerprint
        var pinned = new Dictionary<string, string> { ["dav.example.test:443"] = "aa" };
        check("cert trust: matching pinned fingerprint is accepted",
            CertificateTrust.Decide("https://dav.example.test/x", Info("aa"), pinned) ==
            CertificateTrustDecision.AlreadyTrusted);
        check("cert trust: pin comparison is exact case-sensitive hex",
            CertificateTrust.Decide("https://dav.example.test/x", Info("AA"), pinned) ==
            CertificateTrustDecision.PromptChanged);
        check("cert trust: pin is scoped to host and port",
            CertificateTrust.Decide("https://other.example.test/x", Info("aa"), pinned) ==
            CertificateTrustDecision.PromptFirstTime);

        // pinned endpoint, different fingerprint
        check("cert trust: a changed pinned certificate is reported as a change",
            CertificateTrust.Decide("https://dav.example.test/x", Info("bb"), pinned) ==
            CertificateTrustDecision.PromptChanged);

        // unknown endpoint
        check("cert trust: an unseen self-signed endpoint asks for the first time",
            CertificateTrust.Decide("https://dav.example.test/x", Info("aa"), empty) ==
            CertificateTrustDecision.PromptFirstTime);

        // a pin on another path of the same endpoint still counts as pinned
        var pinnedOnOtherPath = new Dictionary<string, string>
        {
            ["dav.example.test:8443"] = "cc",
        };
        check("cert trust: a pin made on another path applies to the endpoint",
            CertificateTrust.Decide("https://dav.example.test:8443/elsewhere.kdbx",
                Info("cc"), pinnedOnOtherPath) == CertificateTrustDecision.AlreadyTrusted);
        check("cert trust: changing the port asks again",
            CertificateTrust.Decide("https://dav.example.test:9443/x", Info("cc"),
                pinnedOnOtherPath) == CertificateTrustDecision.PromptFirstTime);
    }
}
