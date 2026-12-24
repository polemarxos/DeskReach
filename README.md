<p align="center"><img src="docs/icon-256.png" width="128" alt="DeskReach icon"></p>

# DeskReach

Remote help for Windows and Android: see and control another PC or phone, straight from one device to the other. No account, and no server in the middle for the screen or files.

## How to use it

1. Open DeskReach on both devices.
2. The person who needs help reads out the address of their device, for example `1234 5678`.
3. The helper types it and presses **Connect**.
4. The other person sees who is asking, chooses what to allow, and presses **Allow**.

A red bar stays on top while someone is connected. **Stop** ends the connection at once.

> Allow only someone you know and asked for help. Banks, Microsoft and shops never ask for this.

## What it does

- Screen, mouse and keyboard, several screens, full screen, real size or fitted
- Files and folders both ways, also by dropping them on the window
- Shared clipboard (text and pictures), chat, voice, and the sound of the other PC
- **Permanent password** (off at first), to reach your own PCs any time
- **Administrator windows** (off at first): also shows administrator questions, the lock screen and the sign-in screen, Ctrl+Alt+Del, and comes back after a restart. It installs a small Windows service; **Remove** takes it away again.
- English and Greek

## Android

- **Help from the phone:** the finger works like a touchpad or touches directly, a pinch zooms, two fingers scroll, a two-finger tap is a right click. The keyboard has Ctrl, Alt, Shift, Win, arrows and F keys.
- **Get help on the phone:** turn on *Get help on this phone*. Every connection needs **Allow**, then Android asks once more about sharing the screen.
- **Accessibility permission:** needed for tapping and typing; without it the helper can only look. Settings > Accessibility > Downloaded apps > DeskReach. If it is grey, try once, then App info > three dots > *Allow restricted settings*.
- From Windows, the mouse is the finger, a right click is Back, and Ctrl+V types the PC's clipboard text.
- Limits set by Android: no permanent password (each time someone must allow the screen), the clipboard is read only while DeskReach is open on the phone, and some apps, such as banks, show a black picture. The phone's own sound is not sent.
- The helper sees only the folder Download/DeskReach, unless you allow all files in Settings.
- Needs Android 8 or later.

## Connection

Both devices connect directly: over the local network, through a port the router opens (UPnP), or through both routers. If neither network allows it (some mobile and company networks), there is no connection; DeskReach never sends your screen through a server.

To find each other, they exchange a few encrypted messages through an [ntfy](https://ntfy.sh) server. You can use your own in Settings, the same one on both sides.

## Security

- The address of a device is made from its own key. The helper's app checks that key, so another device can't pose as it. After the first connection it also remembers the key itself.
- Everything is encrypted from one device to the other (ECDH P-256, AES-256-GCM).
- The password is never sent or saved, only a slow hash. After five wrong tries it locks for longer and longer.
- After three refusals nobody can ask again for five minutes.
- The service runs its own copy from Program Files, which only an administrator can change. Files are always copied by the app of the signed-in user, never by the service.

## Good to know

- Moving parts of the screen (video, scrolling) are sent as H.264, made by the graphics card when it can, otherwise by the processor. Still parts follow as sharp pictures. If a PC has no H.264 (Windows N without the Media Feature Pack), DeskReach uses pictures only.
- The keyboard works by key position, so the language is the one selected on the other PC.
- The exe is not signed, so Windows may warn the first time.

## Build

.NET 10 SDK: `dotnet build DeskReach/DeskReach.vbproj` and `dotnet test tests/DeskReach.Tests/DeskReach.Tests.vbproj`

Android, in `android/`: `./gradlew assembleRelease`. The version number comes from the Windows project. `android/interop` runs the Windows app's own connection code on Linux, as the other side in the Android tests.

License: MIT
