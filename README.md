# MicPilot

<img src="assets/screens/window.png" alt="The MicPilot window" width="66%"> <img src="assets/screens/menu.png" alt="The menu of the tray icon" width="30%">

One microphone and one camera for every call on Windows 11. MicPilot listens to all your microphones and
sends only the best one, and does the rest of a call around it: noise cancellation, mute for every app,
translation in your own voice, notes, and a camera switch that does not throw you out of the meeting.

Everything runs on your PC. No account, no cloud, no recording leaves the computer.

## Install

**[Download MicPilot-Setup.exe](https://github.com/harshmahilang7/MicPilot/releases/latest/download/MicPilot-Setup.exe)** (127 MB, Windows 11, 64-bit)

1. Run it. It is not signed yet, so Windows may say "Windows protected your PC": choose **More info**, then **Run anyway**.
2. Tick the AI parts you want, or none. They can be downloaded later in the window under **AI models**.
3. In Discord, Zoom, Meet or Teams choose **MicPilot** as the microphone and **MicPilot Camera** as the camera.

The setup brings the driver of the microphone ([usbip-win2](https://github.com/vadimgrn/usbip-win2)) and, if it is missing, Microsoft's .NET 10.
Current version: 0.9.7. SHA-256: `bb7a9b354c9dc29401acbbe5cc7752e37e437ada50d3988836d37ae7346806b2`

Something does not work? [Tell us](https://github.com/harshmahilang7/MicPilot/issues).

## What it does

| Feature | What you get |
|---|---|
| **Best mic by itself** | Headset, Bluetooth, USB and laptop mics are all watched. Apps see a single mic, "MicPilot", and never notice a change. |
| **Mute everywhere** | One click or shortcut mutes every app, also those that use a mic directly (their mic is muted in Windows meanwhile). Toggle or push-to-talk with one and the same key. |
| **Noise cancellation** | Three strengths. |
| **Echo cancellation** | With speakers instead of headphones, what they play is taken out of your mic, so nobody hears themselves. |
| **Only my voice** | Other people in the room are left out, after you registered your voice once. |
| **Speak Hindi, be heard in English** | Your own voice, translated on this PC. "Confident" also removes hesitation, in English too. |
| **Speak fluent Hindi** | Halting Hindi comes out fluent. |
| **Learns how you speak** | Practise sentences, correct mistakes; names are picked up by themselves. |
| **Notes** | What you say, or a whole meeting with summary and tasks, as text files. The others are told apart by their voices (Person 1, Person 2); you can put in their names, rename and delete notes. |
| **MicPilot Camera** | The full quality of your camera, or the size and speed you choose. "Camera off" shows black in the meeting, "on" brings you back without joining again. Choose "MicPilot Camera" in the app for it. |
| **Keeps running** | If a part ever fails it starts again within seconds, and your microphone stays connected, also during updates. |
| **Settings per app** | For example translation in Discord only. |

## How much it needs

| What is on | RAM | Graphics memory |
|---|---|---|
| **Basic:** best mic, mute, noise cancellation, no app uses the mic | **30 MB** | – |
| **Basic,** during a call | **45 to 55 MB** | – |
| Basic + only my voice | about 210 MB | – |
| Basic + MicPilot Camera | about 70 MB, more for 4K | – |
| Basic + translation to English | about 4.9 GB | 7.7 GB |
| Basic + fluent Hindi | about 4.7 GB | 6.1 GB |

What is switched off takes no memory. The details:

Measured on one PC (Windows 11, RTX 5070 Ti 16 GB) on 29 December 2026. Yours will differ somewhat.

### Always running: 30 MB of RAM at rest, 45 to 55 MB while an app uses the mic, no graphics memory

Measured on 31 December 2026, as the Task Manager shows it.

| Program | Does | RAM |
|---|---|---|
| `MultiMic.exe` | tray icon, menu | 2–9 MB |
| `MultiMic.Engine.exe` | sound: choosing, noise, echo, mute | 15–25 MB |
| `MultiMic.Mic.exe` | the "MicPilot" microphone | 5–22 MB |

### Only while switched on

| Feature | Program | RAM | Graphics memory | When |
|---|---|---|---|---|
| Only my voice / Improve my voice | `MultiMic.Voice.exe` | +160 MB | – | while on; for improving only beside the translation |
| The MicPilot window | `MultiMic.Window.exe` | +32 MB | – | while the window is open |
| MicPilot Camera | `MultiMic.Camera.exe` | +19 MB | – | while an app shows the camera |
| Translation to English | `llama-server.exe` + `crispasr.exe` | +4.8 GB | +7.7 GB | while on; ready after 15 to 20 s |
| Fluent Hindi | the same two | +4.6 GB | +6.1 GB | while on |
| Notes | `llama-server.exe` | about +3.9 GB (estimate) | not measured | a few seconds every few minutes |

### Delay

| | From your last word to the answer |
|---|---|
| Ordinary speech, no translation | the delay of the microphone, nothing noticeable added |
| English, push-to-talk | 0.1 s for "yes" or "no", 0.3 to 0.5 s for sentences |
| English, open mic | 0.4 to 0.7 s |
| Fluent Hindi | 0.6 to 1 s |

### On disk

| Part | Needed for | Size | Optional |
|---|---|---|---|
| MicPilot itself | everything | 62 MB | no |
| Programs for the models (NVIDIA) | translation, notes | 1.6 GB | yes |
| Gemma 4 E4B (`gemma-e4b`, `gemma-mm`) | translation, fluent Hindi, notes | 4.9 GB | yes |
| Qwen3-TTS 1.7B (`tts-1.7b`, `tts-tok`) | English in your voice | 2.2 GB | yes |
| Chatterbox v3 (`chatterbox-v3-*`) | fluent Hindi | 1.0 GB | yes |

Translation is meant for an NVIDIA card with 12 GB or more. Without the models, all the rest works. Tick what you want in the setup, or download it later
in the window under **AI models**; a download goes on after a lost connection or a restart.

## Please tell people

- The translated voice is made by AI from recordings of **your own** voice. Register no one else's, and tell
  the people you talk to that they hear a translation. MicPilot asks you to agree to that first.
- Meeting notes write down what others say. Tell them; in many places the law requires it.

## Privacy

This program will not transfer any information to other networked systems unless specifically requested by the user or the
person installing or operating it. Voice, notes and recordings stay on your PC. Details: [PRIVACY.md](PRIVACY.md).

- Your registered voice, corrections and learned names are encrypted for your Windows account.
- Voice samples (only if you turn on "Improve my voice") are ordinary WAV files in a folder you can open and delete.
- The log holds times and device names, never what was said.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).
*Applied for: until it is granted, the downloads are not signed.*

- Committers and reviewers: [harshmahilang7](https://github.com/harshmahilang7)
- Approvers: [harshmahilang7](https://github.com/harshmahilang7)
- Every setup is built from this source code by [GitHub Actions](https://github.com/harshmahilang7/MicPilot/actions), and each release is approved by hand.
- Privacy policy: [PRIVACY.md](PRIVACY.md)

## Licence

[MIT](LICENSE). How to build it: [BUILD.md](BUILD.md). MicPilot builds on other open-source projects, among them .NET, NAudio, RNNoise, WebRTC, sherpa-onnx, usbip-win2, llama.cpp
and CrispASR; the full list is in [THIRD-PARTY.md](THIRD-PARTY.md).
