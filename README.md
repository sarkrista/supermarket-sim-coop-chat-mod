# Co-op In-Game Chat for Supermarket Simulator

Adds a lightweight in-game text chat for co-op sessions with customizable window position, size, and font scaling.

## Features
* Quick chat toggle and message sending with the `Enter` key.
* Customizable chat window position and dimensions to fit any screen.
* Adjustable text size on the fly using the `/fontsize` command.

## Controls & Commands
* `Enter` — Open chat / Send message.
* `/fontsize <10-30 | auto>` — Change the chat font size (e.g., `/fontsize 16`).
* **Window position & size:** drag & resize with mouse.

## Requirements & Compatibility
* **BepInEx 6.0.0-be (Unity IL2CPP, Windows x64)** — tested on build `6.0.0-be.785`.
* **Co-op Note:** **ALL** players in the lobby (both host and clients) must have this mod installed to send and receive messages.

## Installation
1. Make sure **BepInEx 6 (IL2CPP)** is already installed and you have launched the game at least once.
2. Put the `SupermarketSimChat.dll` file into `BepInEx\plugins\`.