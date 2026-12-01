// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using Keepassity.ViewModels;

namespace Keepassity.App;

public sealed partial class MainWindow
{

    /// <summary>
    /// Creates the WebDAV client, asking the user to confirm a self-signed server
    /// certificate first (SY-04: explicit trust with fingerprint, never a global
    /// validation bypass). Publicly trusted certificates need no prompt.
    /// </summary>
    private async Task<WebDavClient> CreateWebDavClientAsync(string url, string username,
        string password)
    {
        if (!CertificateTrust.IsHttpsAbsolute(url))
        {
            return new WebDavClient(url, username, password);
        }
        Uri uri = new(url);
        TlsCertificateInfo info;
        try
        {
            info = await WebDavTls.ProbeAsync(uri.Host, uri.Port);
        }
        catch (WebDavException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new WebDavException(
                Loc.T("Could not check the TLS certificate of {0}:{1}: {2}",
                    uri.Host, uri.Port, ex.Message));
        }
        string key = CertificateTrust.TrustKey(url);
        CertificateTrustDecision decision =
            CertificateTrust.Decide(url, info, Settings.TrustedCertificates);
        switch (decision)
        {
            case CertificateTrustDecision.PubliclyTrusted:
                return new WebDavClient(url, username, password);
            case CertificateTrustDecision.AlreadyTrusted:
                return new WebDavClient(url, username, password, info.Sha256FingerprintHex);
            case CertificateTrustDecision.NotHttps:
                return new WebDavClient(url, username, password);
        }
        bool changed = decision == CertificateTrustDecision.PromptChanged;
        if (!await ConfirmWebDavCertificateAsync(info, changed))
        {
            throw new WebDavException(Loc.T(
                "The certificate presented by {0} was not trusted, so the connection was " +
                "cancelled.", info.Endpoint));
        }
        Settings.TrustedCertificates[key] = info.Sha256FingerprintHex;
        _settingsStore.Save();
        AppLog.Info("trusted WebDAV certificate for " + key +
                    " (sha256 " + info.Sha256FingerprintHex + ")");
        return new WebDavClient(url, username, password, info.Sha256FingerprintHex);
    }

    private async Task<bool> ConfirmWebDavCertificateAsync(TlsCertificateInfo info, bool changed)
    {
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = changed
                ? Loc.TLong("Dialog.CertificateChangedBody",
                    "The server's certificate changed since it was trusted. Only continue " +
                    "if you changed it yourself or an administrator did.")
                : Loc.TLong("Dialog.CertificateUntrustedBody",
                    "Windows does not trust this server's certificate. That is normal for a " +
                    "self-signed certificate; only trust it if you installed the server or " +
                    "an administrator gave you this fingerprint."),
            TextWrapping = TextWrapping.Wrap,
        });
        void AddRow(string label, string value)
        {
            var row = new StackPanel { Spacing = 1 };
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            });
            row.Children.Add(new TextBlock
            {
                Text = value,
                FontFamily = new FontFamily("Consolas"),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
            content.Children.Add(row);
        }
        AddRow(Loc.T("Server"), info.Endpoint);
        AddRow(Loc.T("Subject"), info.Subject);
        AddRow(Loc.T("Issuer"), info.Issuer);
        AddRow(Loc.T("Expires"), info.NotAfter.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        AddRow(Loc.T("SHA-256 fingerprint"), info.Sha256FingerprintHex);
        var dialog = new ContentDialog
        {
            Title = changed
                ? Loc.T("Server certificate changed")
                : Loc.T("Trust this server certificate?"),
            Content = content,
            PrimaryButtonText = Loc.T("Trust"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Root.XamlRoot,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
