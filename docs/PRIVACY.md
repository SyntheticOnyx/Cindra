# Cindra: Privacy

Last updated: December 31, 2026.

**The developer collects no data.** Cindra has no server of its own, no accounts, no telemetry, no ads and no automatic error reporting.

## What the other people in a room receive

- Your name and profile picture.
- Your voice, your screen and any computer sound you choose to share.
- Your connection quality (ping and packet loss) and, when you hide someone's shared screen, that person learns you are not watching it.
- The messages, files, images and voice notes you send, including pinned messages.
- Your reactions, with your name.
- Editing or deleting a message updates it on the screens of the people in the room. It cannot take back what was already read, saved or copied.
- If the host turns on recent messages (Settings, under Profile; off by default), people who join later also receive up to the last 50 messages sent while it was on, within a size limit. They are kept only in the memory of the host's computer and are discarded when the room closes or the option is turned off. The chat says when a room has this on.
- The host sees the IP address of everyone who connects, uses it for bans and relays the content to the others. The ban list is kept in memory only and is cleared when the room closes.

These people can save or record what they receive.

The traffic between each computer and the room is encrypted, and the room password is never sent over the network. The computer of whoever created the room decrypts everything in order to pass it on, so that person can read all of it.

## Connections to other websites

- When a link appears in the chat, the program contacts that website to build a preview, including the address of the preview picture, which may be on another server. Those websites learn your IP address.
- When you paste the address of a GIF, the program downloads the image from that website.
- When the program opens, it asks GitHub whether a newer version exists. GitHub learns your IP address; nothing about you or your rooms is sent. You can turn this off in Settings, under Profile.
- If you choose to update from inside the program, it downloads the new version from GitHub.

Otherwise the program only communicates with the room.

## What stays on your computer

- `%APPDATA%\Cindra`: your name, picture, last address used, language, volumes (linked to people's names), shortcuts and preferences. Room passwords are not saved.
- `%TEMP%\Cindra`: temporary copies of media opened in the chat.
- `%APPDATA%\Cindra\crash.log`: technical details of program errors, written only if one happens. It is never sent anywhere.
- Files you choose to save.

To erase everything, close the program and delete those two folders.

## Your requests

The developer receives and stores no data about users, so there is nothing to access, correct or delete on the developer's side. Requests about what was shared in a room go to the people who were in it.

Questions can be asked in [GitHub Issues](https://github.com/SyntheticOnyx/Cindra/issues). They are public, so do not post personal data there.
