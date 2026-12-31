<p align="center">
  <img src="docs/images/banner.png" alt="Cindra" width="900"/>
</p>

<p align="center">
  <b>Voice, chat and screen sharing, straight between you and your friends.</b><br/>
  No account. No sign-up. No company server.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square" alt="Windows 10 and 11"/>
  <img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" alt=".NET 10"/>
  <img src="https://img.shields.io/badge/encryption-AES--256-A0282C?style=flat-square" alt="AES-256 encryption"/>
  <img src="https://img.shields.io/badge/license-AGPL--3.0-3F3F46?style=flat-square" alt="AGPL-3.0 license"/>
</p>

<p align="center">
  <a href="https://github.com/SyntheticOnyx/Cindra/releases"><b>Download</b></a> ·
  <a href="#-features">Features</a> ·
  <a href="#-quick-start">Quick start</a> ·
  <a href="docs/TROUBLESHOOTING.md"><b>Help</b></a> ·
  <a href="#-security">Security</a> ·
  <a href="#-build-from-source">Build</a>
</p>

<p align="center">
  <img src="docs/images/room.png" alt="A Cindra room with participants, a shared screen and the chat" width="900"/>
</p>

Cindra is a lightweight, open-source alternative to Discord and Google Meet for small groups of people who know each other. One person creates a room and the others connect directly to it.

---

## ✨ Features

### 🎙️ Voice

- Compressed voice with **echo cancellation** and a **noise filter** (RNNoise)
- **Push to talk**, plus global shortcuts that keep working while you are in a game
- Microphone test with adjustable sensitivity
- Volume per person, and an optional **overlay** showing who is talking

### 🖥️ Screen sharing

- A full screen, a window or a fullscreen/borderless application
- **480p to 1080p** at 30 or 60 FPS, in H.264
- Upload limit with automatic quality adjustment and recovery of lost packets
- Optional **computer sound** in stereo, limited to the chosen window or application when possible
- **Pause** the stream with a button or a shortcut: viewers see a pause screen and hear no computer sound
- **Picture-in-picture**, several streams at once, and you can see who is watching yours

### 💬 Chat

- Text, images, GIFs, videos, files and **voice messages** (up to 5 minutes)
- **Reply**, **react**, **edit** and **delete**
- More than 1,100 **color emojis** in eight categories, with your most used ones on top; an emoji sent on its own shows larger
- Up to 10 pinned messages, search (**Ctrl+F**), link previews, drag and drop, typing indicator
- **@mentions** with name suggestions, a highlight and a notification
- Optional recent history for people who join later (off by default)

### 🛡️ Room control and comfort

- The host can kick, ban or **lock the room**; anyone can mute another person's voice or chat on their own side
- **Streamer mode** keeps addresses hidden and removes names and messages from Windows notifications
- Ping indicator and automatic reconnection
- Profile pictures, desktop notifications, sounds and system tray support
- Available in **English**, **Deutsch**, **Español**, **Français**, **Italiano**, **Português (Brasil)**, **Русский**, **한국어**, **日本語** and **简体中文**; more languages can be added with a single JSON file
- Your name, devices, shortcuts and preferences are remembered

---

## 📸 Screenshots

<p align="center">
  <img src="docs/images/lobby.png" alt="Lobby: choose a name, then create or join a room" width="900"/>
</p>

<table align="center">
  <tr>
    <td align="center" valign="middle"><img src="docs/images/settings.png" alt="Audio settings" width="580"/></td>
    <td align="center" valign="middle"><img src="docs/images/emoji-picker.png" alt="Emoji picker" width="270"/></td>
  </tr>
  <tr>
    <td align="center"><sub>Audio settings</sub></td>
    <td align="center"><sub>Emoji picker</sub></td>
  </tr>
</table>

---

## 🚀 Quick start

1. Download `Cindra-...-Windows.zip` from the [**Releases**](https://github.com/SyntheticOnyx/Cindra/releases) page.
2. Extract it and run `Cindra.exe`, keeping the `Languages` folder next to it. No .NET installation is needed.
3. **Host:** type your name, optionally a password, and click **Create Room**. Send your address to your friends.
4. **Guests:** type your name, the host's address and the password, and click **Join Room**.

To update, click **Update to version ...** in the lobby when it appears, or download the new zip.

**Requirements:** Windows 10 (version 2004 or later) or Windows 11, 64-bit.

> [!NOTE]
> The executable is not digitally signed, and the app captures the screen and audio and reads your shortcut keys in the background, so Windows SmartScreen or antivirus software may flag new releases. You can inspect the source code here or build it yourself.

### 🌐 Connecting

| Where your friends are | What to use |
| --- | --- |
| Same local network | The host's local IP address |
| Over the internet (easiest) | A virtual network such as **Radmin VPN**, Hamachi, ZeroTier or Tailscale |
| Over the internet (manual) | Port forwarding on the host's router |

The host must be reachable on **TCP 5500** and **UDP 5501**. Allow the app in the Windows Firewall when asked.

### 🎮 Picture quality

Heavy 3D games need more bandwidth than 2D ones. If the image gets blocky when the camera moves, raise the **upload limit** in the stream settings (20 Mbps or more, if your internet allows it) or choose 1080p at 30 FPS. The limit is shared between viewers.

---

## 🔐 Security

Everything exchanged with the room (chat, files, voice and screen) is encrypted with **AES-256**, and the password is never sent over the network.

Please know the limits:

- There is no certificate or central server. A **strong password that you use nowhere else** is what protects you from someone able to intercept and alter your connection. Without a password, encryption only protects against eavesdropping.
- Whoever creates the room can read everything, since all traffic passes through their computer.
- The encryption has **not been independently audited**.
- Everyone in a room needs a version of Cindra with encryption.

Share your address only with people you know.

---

## 🔧 Build from source

You need **Visual Studio** with the *.NET desktop development* workload and the **.NET 10 SDK**.

```bash
git clone https://github.com/SyntheticOnyx/Cindra
```

The repository uses SHA-256, so keep Git up to date. Open `Cindra.slnx` and press `F5`, or publish from the command line:

```bash
dotnet publish src/Cindra.csproj -c Release -r win-x64 --self-contained true -p:EnableSourceControlManagerQueries=false -o publish
```

### Project structure

| Path | Contents |
| --- | --- |
| `src/MainWindow/` | Custom borderless WPF interface: lobby, room, chat, stream tiles, settings and voice controls |
| `src/Network/` | Room server (host), room client and local address detection |
| `src/Core/` | Binary protocol, configuration, localization, global hotkeys, notifications and file safety checks |
| `src/Media/` | Audio, noise suppression, screen capture, H.264 encoding and video rendering |
| `src/Languages/` | JSON localization files |
| `docs/` | Terms of use, privacy notice, third-party notices and screenshots |
| `Assets/` | Icon and logo |
| `.github/workflows/` | Builds the app and attaches the `.zip` to each published release |

---

## 📄 Legal

- **Not intended for children.** Read the [Terms of Use and safety guide](docs/TERMS.md) and the [Privacy notice](docs/PRIVACY.md).
- **Third-party components:** the noise filter uses RNNoise (Mozilla, Jean-Marc Valin, Xiph.Org) through RNNoise.NET (Yellow Dog Man Studios). See [THIRD-PARTY-NOTICES.txt](docs/THIRD-PARTY-NOTICES.txt).
- **Disclaimer:** this software is provided as is, for private communication between people who know each other. It is not affiliated with Discord or Google. You are responsible for what you share through it and for complying with the laws and terms that apply to you.
- **License:** [GNU Affero General Public License v3.0](LICENSE).

---

<p align="center">Created by <b>Gustavo Prada Hinkel</b> — MrGukel • SyntheticOnyx</p>
