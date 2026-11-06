Third-party software in Companion
=================================

Companion's Windows app ships with the following open-source components. Their full
license texts follow in the release's THIRD-PARTY-NOTICES.txt (assembled by
`npm run package:release` from the packages themselves).

| Component | Used for | License |
|---|---|---|
| .NET runtime, ASP.NET Core, Windows Forms (Microsoft) | The app itself (self-contained) | MIT, plus the third-party notices of the .NET runtime packs |
| QRCoder 1.8.1 | The pairing QR code | MIT |
| React 19 and React DOM 19, scheduler | The phone app | MIT |
| jsQR 1.4.0 | The phone app's QR scanner | Apache License 2.0 |

Online services the app uses (no code from them is included): dynv6 (DNS) and Let's
Encrypt (certificates). Their own terms apply to your accounts with them.
