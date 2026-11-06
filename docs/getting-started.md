# Getting started on Windows

For someone setting up Companion on their own PC and iPhone. You need about 10 minutes, the PC and the iPhone on
the same home Wi-Fi, and an e-mail address. No developer tools.

## 1. Download and start

1. Download `Companion-<version>-win-x64.zip` (and, if offered, its `.sha256`).
   - To check it, run in PowerShell: `Get-FileHash .\Companion-<version>-win-x64.zip`. The result should match
     the `.sha256` file.
2. Right-click the ZIP › **Properties**. If it says the file came from another computer, tick **Unblock** › OK.
3. Extract it, for example to `%LOCALAPPDATA%\Programs\Companion`. Any folder you own works; Companion never
   writes into it.
4. Double-click **Companion.exe**.
   - **SmartScreen:** "Windows protected your PC" means the Alpha isn't code-signed. Choose **More info › Run
     anyway** only if the ZIP came from the project's release page.
   - **Administrator rights:** Companion never asks for them.

## 2. The setup (in Companion's window)

| Step | What you do | What Companion does |
|---|---|---|
| Welcome | Get started | — |
| Your network | Allow it, if it's your own home network | Remembers the network by its Windows ID; phones can't connect on any other |
| Secure connection | Create a dynv6 account, add an HTTP token on dynv6's Keys page, paste it; choose "Create a new private name"; agree to Let's Encrypt's terms | Keeps the token encrypted; creates `pc-….dynv6.net`; gets the certificate (1 to 3 minutes); renews it by itself |
| Getting ready | Wait a few seconds; when Windows Firewall asks, choose **Allow** | Starts, points the name at this PC, checks the network |
| Pair your iPhone | Scan the QR code with the iPhone's Camera, open the link in Safari, compare the code, **Approve** on the PC | Trusts that iPhone; it reconnects by itself from then on |
| You're all set | Optionally tick **Start Companion when I sign in** | — |

**On the iPhone:** in Safari, tap **Share › Add to Home Screen**. Companion then opens full screen like an
app, and keeps its pairing longer than a Safari tab does.

**If you stop halfway:** start Companion again. The setup continues where it stopped, and nothing you already
completed is lost.

## 3. Every day

- **Where it is:** Companion runs in the notification area (^ next to the clock).
  - **Double-click its icon:** the window.
  - **Right-click:** the menu (Pair a new phone, Quit).
- **The icon:**

  | Look | Meaning |
  |---|---|
  | Plain mark | Ready |
  | Green dot | A phone is connected |
  | Amber dot | Waiting (for example, a network you haven't allowed) |
  | Red dot | Not running; the window says why |
- **The Overview page** shows the network, the phone and the secure connection, plus anything that needs you.
- **The certificate** renews about every two months, without disconnecting the iPhone. If a renewal fails,
  the Overview says so and retries later by itself (Settings › **Renew now** tries at once).

## Troubleshooting

| What you see | What to do |
|---|---|
| The iPhone can't open the page | Is it on the same Wi-Fi, and not a guest network? Did Windows Firewall get an **Allow**? (Windows Security › Firewall & network protection › Allow an app through firewall.) |
| "Your router's DNS may hide this kind of address" | Some routers block public names that point to a home address ("DNS rebinding protection"). Allow `dynv6.net` in the router's DNS settings, or use another DNS on the PC and iPhone. Companion never changes these settings itself. |
| "Waiting: this network isn't allowed yet" | You're on a network you haven't allowed. Allow it from the Overview only if it's your own. |
| "Not running: another Companion is using the port" | Another copy is running (perhaps a developer console host). Quit it, then choose **Try again**. |
| "Not running: the HTTPS certificate needs attention" | Settings › Secure connection › **Renew now**. If dynv6 or Let's Encrypt refused, the message says why and when Companion retries. |
| dynv6 says the token is wrong | Create a new token on dynv6's Keys page and set up the secure connection again (Settings). |
| The name stopped working weeks later | dynv6 may delete accounts it considers inactive. Set up the secure connection again with a new name, then pair the iPhone again. |

**More detail:**
- **Activity (in the window):** what happened, in order.
- **`%LOCALAPPDATA%\Companion\desktop-errors.log`:** unexpected errors. It never holds tokens, codes or text you
  typed.
- **Network problems:** [connection-troubleshooting.md](connection-troubleshooting.md).

## Removing Companion

1. In Settings, untick **Start with Windows**.
2. Quit Companion (right-click the icon › Quit).
3. Delete its folder.
4. To remove your data too, delete `%LOCALAPPDATA%\Companion` (settings, trusted phones, certificate, token).
   You can also delete the name or the account on dynv6.com.
