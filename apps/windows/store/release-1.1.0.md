# Klarbefund for Windows 1.1.0

The Microsoft Store has `1.0.1.0`. This is the first update.

## What's new (Partner Center, "What's new in this version")

**English**

```text
• Safer transfer: a phone app that supports it encrypts every report with the secret from the pairing code, on top of the encrypted connection. The secret itself is no longer sent.
• New pairings use a stronger certificate (384 bits). Klarbefund tells you when your pairing still uses the older one.
• Klarbefund shows whether the connection uses the new quantum-safe standard (ML-KEM), and how to turn it on in Windows 11 24H2 or later.
• The key to your health graph is now also protected by your Windows account.

After the update: please make a new pairing code once and scan it with your phone. Your health graph stays as it is.

Good to know: if an administrator resets the password of your local Windows account (changing it yourself is fine), the graph on this PC can no longer be opened. You can send your reports again from your phone, but not answers you gave only on this PC.
```

**Deutsch**

```text
• Sicherere Übertragung: Eine Handy-App, die das unterstützt, verschlüsselt jeden Befund zusätzlich zur verschlüsselten Verbindung mit dem Geheimnis aus dem Kopplungscode. Das Geheimnis selbst wird nicht mehr gesendet.
• Neue Kopplungen nutzen ein stärkeres Zertifikat (384 Bit). Klarbefund sagt Ihnen, wenn Ihre Kopplung noch das ältere nutzt.
• Klarbefund zeigt, ob die Verbindung den neuen quantensicheren Standard (ML-KEM) nutzt und wie Sie ihn in Windows 11 ab 24H2 einschalten.
• Der Schlüssel zu Ihrem Gesundheitsgraphen ist jetzt zusätzlich durch Ihr Windows-Konto geschützt.

Nach dem Update: Bitte erstellen Sie einmal einen neuen Kopplungscode und scannen Sie ihn mit Ihrem Handy. Ihr Gesundheitsgraph bleibt, wie er ist.

Gut zu wissen: Setzt ein Administrator das Passwort Ihres lokalen Windows-Kontos zurück (selbst ändern ist kein Problem), lässt sich der Graph auf diesem PC nicht mehr öffnen. Ihre Befunde können Sie erneut vom Handy senden, Antworten, die Sie nur auf diesem PC gegeben haben, nicht.
```

## Store description: one correction

The listing names an "ECDSA-P-256" certificate. New pairings use P-384 from this version on, so replace it with "ECDSA-P-384" in both languages.

## Notes for certification

```text
runFullTrust: the app is a WinUI 3 desktop app with an embedded database and a local MCP helper (klarbefund-mcp.exe).
unvirtualizedResources: klarbefund-mcp.exe is started by AI clients outside the package and must read the same folder (%LOCALAPPDATA%\Klarbefund); the app also writes the Claude Desktop configuration when the user asks for it.
privateNetworkClientServer: the phone sends reports to this PC over the local network. The receiver answers private addresses only.
No account and no sign-in are needed. To look around without a phone, start the app. If Windows Hello is set up, the app asks for it, then opens with an empty health graph.
```

## Steps

1. Take the `.msix` from the artifact `klarbefund-windows-store` of the last [windows run on `main`](https://github.com/ma3u/relate-hackathon-team/actions/workflows/windows.yml?query=branch%3Amain). It is unsigned, which is right for Partner Center: the Store signs it. CI has installed and started the same package.
2. On a PC with the Store version and a synthetic graph, install the new package over it (a package flight is the easiest way, since it is signed by the Store) and check that the graph still opens. This also tries the key change (`KBT1` to `KBT2`) on a real TPM, which CI cannot do.
3. In [Partner Center](https://partner.microsoft.com/dashboard), start an update of `9N03BJV0PRJQ`, replace the package and paste the texts above. Under **Pricing and availability**, **Discoverability**, choose **Make this product available but not discoverable in the Store** and **Stop acquisition**: the app is for testers only. Then submit.
4. After certification, install it with a promotional code on a clean Windows 11 PC, and go through the pairing and Claude tests in [issue #83](https://github.com/ma3u/relate-hackathon-team/issues/83).

The [privacy policy](https://klarbefund.mabu.red/privacy.html) does not describe the Windows app yet (issue #83).
