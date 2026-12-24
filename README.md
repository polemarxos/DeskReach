<p align="center"><img src="docs/icon-256.png" width="128" alt="DeskReach icon"></p>

# DeskReach

Remote help for Windows: see and control another PC, straight from one PC to the other. No account, and no server in the middle for the screen or files.

## How to use it

1. Open DeskReach on both PCs.
2. The person who needs help reads out the address of their PC, for example `K7P-Q2X-MDA`.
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

## Connection

Both PCs connect directly: over the local network, through a port the router opens (UPnP), or through both routers. If neither network allows it (some mobile and company networks), there is no connection; DeskReach never sends your screen through a server.

To find each other, the PCs exchange a few encrypted messages through an [ntfy](https://ntfy.sh) server. You can use your own in Settings, the same one on both PCs.

## Security

- The address of a PC is made from its own key. The helper's app checks that key, so another PC can't pose as it.
- Everything is encrypted from one PC to the other (ECDH P-256, AES-256-GCM).
- The password is never sent or saved, only a slow hash. After five wrong tries it locks for longer and longer.
- After three refusals nobody can ask again for five minutes.
- The service runs its own copy from Program Files, which only an administrator can change. Files are always copied by the app of the signed-in user, never by the service.

## Good to know

- Moving parts of the screen (video, scrolling) are sent as H.264, made by the graphics card when it can, otherwise by the processor. Still parts follow as sharp pictures. If a PC has no H.264 (Windows N without the Media Feature Pack), DeskReach uses pictures only.
- The keyboard works by key position, so the language is the one selected on the other PC.
- The exe is not signed, so Windows may warn the first time.

## Build

.NET 10 SDK: `dotnet build DeskReach/DeskReach.vbproj` and `dotnet test tests/DeskReach.Tests/DeskReach.Tests.vbproj`

License: MIT
