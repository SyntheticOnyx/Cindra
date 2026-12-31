# Help: common problems

Click a problem to open it. When Cindra shows an error message, read it first: it usually says what is wrong.

<details>
<summary><b>I cannot join the room</b></summary>

- Make sure the host has clicked **Create Room** and still has Cindra open.
- Type only the address, without a port, such as `26.6.173.178`.
- If you are not on the same local network, both of you need the same virtual network (Radmin VPN, Hamachi, ZeroTier or Tailscale), turned on and connected. The host must send you the address of that network.
- The host must allow Cindra in the Windows Firewall, on **TCP 5500** and **UDP 5501**. An antivirus with its own firewall may need the same permission.
- If the room has a password, type it exactly. After too many wrong attempts, wait a minute.
- Everyone needs the same version of Cindra.
</details>

<details>
<summary><b>I cannot create a room</b></summary>

- Close any other Cindra window: the ports may already be in use by a room you opened before.
- If there is none, another program, antivirus or firewall may be holding port 5500 or 5501.
</details>

<details>
<summary><b>Others cannot hear me</b></summary>

- Check that **Mute Mic** is off.
- In **Settings > Audio**, choose the right microphone and use **Test microphone**. If your voice does not pass the marker, adjust the sensitivity.
- If push to talk is on, set a talk key and hold it while you speak.
- In Windows, open **Settings > Privacy & security > Microphone** and allow desktop apps to use it.
</details>

<details>
<summary><b>I cannot hear the others</b></summary>

- Check that **Mute Audio** is off and the **Voice** volume is up.
- In **Settings > Audio**, choose the right audio output.
- Check that you have not muted that person, or lowered their volume, in the participants list.
</details>

<details>
<summary><b>The shared screen stutters or looks blocky</b></summary>

- The person sharing can raise the **upload limit** in **Stream setup**, if their internet allows it, or choose a lower resolution or 30 FPS.
- The limit is shared between viewers, so more viewers mean less quality for each one.
- Heavy 3D games need more bandwidth than 2D ones.
</details>

<details>
<summary><b>Windows or the antivirus blocks Cindra</b></summary>

The executable is not digitally signed, and the app captures the screen and audio and reads your shortcut keys in the background, so it may be flagged. Download it only from this repository's Releases page. If you prefer, inspect the source code and [build it yourself](../README.md#-build-from-source).
</details>

<details>
<summary><b>My shortcuts do not work in a game</b></summary>

If the game runs as administrator, the shortcuts may not be detected. Exclusive fullscreen games also cover the overlay that shows who is talking; use borderless mode to see it.
</details>

---

Still stuck? Open an [issue](https://github.com/SyntheticOnyx/Cindra/issues) with what you did, the message shown and your Cindra version. Do not post your IP address or password.
