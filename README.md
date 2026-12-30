# Coop In-Game Chat & Media Player for Supermarket Simulator

Adds a lightweight in-game text chat and audio player for coop sessions. Chat with your lobby using customizable keybinds, window layouts, and font scaling, and stream audio from direct URLs, internet radio, and supported media platforms simultaneously for everyone in the room.

## Features

### In-Game Chat
* Quick chat toggle with `F6` (rebindable) and message sending with `Enter`.
* Customizable chat window position and dimensions to fit any screen.
* Adjustable text size and open hotkey on the fly via chat commands or config file (`BepInEx\config\SupermarketSimChat.ini`).
* Full clipboard support (`Ctrl+C`, `Ctrl+V`, `Ctrl+X`, `Ctrl+A`), message history navigation (`Up`/`Down`), Alt-codes, and quick symbol buttons.

### Coop Media Player
* **Synchronized Room Playback:** Broadcasts audio commands to all connected players via Photon events.
* **Direct Stream & Radio Support:** Plays `.mp3`, `.ogg`, `.wav`, and Icecast/Shoutcast radio streams directly in memory without saving files to disk.
* **External Media Platform Support:** Automatically resolves and converts links from sites like SoundCloud via `yt-dlp` and `ffmpeg`.
* **Built-in Volume Control:** Adjust local playback volume on the fly.

## Controls & Commands

### Chat Controls
* `F6` *(default)* — Open chat.
* `Enter` — Send message.
* `Esc` — Close chat (preserves your unsent draft).
* `/chatkey <key>` — Change the key to open chat (e.g., `/chatkey T`, `/chatkey F6`, `/chatkey Enter`).
* `/fontsize <10-30 | auto>` — Change the chat font size (e.g., `/fontsize 16`).
* `/chatreset` — Reset window position, size, font scaling, and hotkey (`F6`) to defaults.
* **Window position & size:** Drag the header to move & drag the bottom-right corner to resize with mouse.

### Media Player Commands
* `/playlink <url>` — Start playing an audio link for everyone in the lobby.
* `/stopplayback` — Stop playback for everyone in the lobby.
* `/volume <0-100>` — Set your local playback volume (e.g., `/volume 50`).

## Requirements & Compatibility
* **BepInEx 6.0.0-be (Unity IL2CPP, Windows x64)** — tested on build `6.0.0-be.785`.
* **Coop Note:** **ALL** players in the lobby (both host and clients) must have this mod installed to send/receive messages and hear synchronized audio.
* **Media Player Dependencies:** Place the following files into the game's root folder (where `Supermarket Simulator.exe` is located):
  * `yt-dlp.exe`
  * `ffmpeg.exe`
  * `deno.exe` (or `qjs.exe` with `yt-dlp.conf` — required by `yt-dlp` for some extra services)
  
  *Note: Processing links from some sites may take a moment since the audio file is downloaded first. Prefer direct `.mp3` links for instant playback.*
  
  *Temporary downloaded audio files are stored in `%TEMP%\SMSLinkAudio`.*

## Installation
1. Make sure **BepInEx 6 (IL2CPP)** is already installed and you have launched the game at least once.
2. Put the `SupermarketSimChat.dll` file into `BepInEx\plugins\`.
3. *(Optional, for media player)* Place `yt-dlp.exe`, `ffmpeg.exe`, and `deno.exe` into the game's root folder.
