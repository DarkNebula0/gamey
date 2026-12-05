# Text-to-speech with macOS voices (`macos-tts`)

Games that read text aloud call Windows' speech API, SAPI (`sapi.dll`, `ISpVoice::Speak`). Overwatch does this for
text chat. In CrossOver's Wine 26.3 nothing came out: Wine's speech engine `msttsengine.dll` was an empty shell, no
voices were registered, and `ISpVoice::SetPriority` failed (Overwatch then stays silent).

The feature `macos-tts` brings two engine patches:

| Patch | What it changes |
|---|---|
| `wine-msttsengine-macos` | `msttsengine.dll` gets a Mac part (`msttsengine.so`) that renders speech with Apple's `AVSpeechSynthesizer`. When the prefix is set up, every installed macOS voice is registered as a SAPI voice. |
| `wine-sapi-voice-status` | `ISpVoice` accepts `SetPriority`/`GetPriority` and alert boundaries and answers `GetStatus` (speaking or done). |

## How the sound travels
`ISpVoice::Speak` (Wine's own, unchanged) → `msttsengine` → `AVSpeechSynthesizer.write(…)` renders the text into
audio buffers → converted to the PCM format SAPI's output uses (the default output is 22050 Hz, 16-bit mono; any
8/16-bit, mono/stereo, 8–48 kHz format works) → back to Windows → SAPI plays it through Wine's audio output
(winmm → CoreAudio).

The engine must produce the output's format itself: otherwise SpVoice resamples with Windows' resampler DMO
(`CLSID_CResamplerMediaObject`), which isn't registered in CrossOver's Wine. Overwatch calls
`SetOutput(NULL, FALSE)` (default output, no format change), so with a fixed engine format every `Speak` failed with
`Failed to create CResamplerMediaObject: 0x80040154` and nothing was heard. So the speech follows the game's volume and audio device, and SAPI's queue, purge, rate and volume
work as on Windows. Rate maps SAPI's −10…10 onto AVSpeech's 0…1 (0 = normal), pitch adjustments in SAPI XML map
onto `pitchMultiplier`, and volume is applied to the samples.

AVSpeechSynthesizer delivers its buffers through the process's main run loop. Wine on macOS keeps the real main
thread in `CFRunLoopRun` for every process, so this works without anything extra.

## Voices
- `gamey bottle init <bottle>` (wineboot) calls `msttsengine`'s `DllRegisterServer` (it is listed in `wine.inf`'s
  `RegisterDllsSection`). It writes one token per macOS voice to
  `HKLM\SOFTWARE\Microsoft\Speech\Voices\Tokens\MacOS_<identifier>` (both registry views) with the attributes SAPI
  programs filter by (Name, Gender, Age, Language as LCID, Vendor = Apple), and sets `DefaultDefaultTokenId`.
  The display name is stored under `409`, the voice's own language and the Windows UI language (Overwatch asks for
  `407` on a German Mac).
- Voices installed on the Mac later (System Settings → Accessibility → Spoken Content → Manage Voices) appear after
  the next `gamey bottle init`.
- Default voice: the voice macOS uses for its own language. `WINE_TTS_VOICE` chooses another one at init time: a voice
  identifier (`com.apple.voice.premium.en-US.Zoe`), a name (`Samantha`) or a language (`en-US`, `en`; the best quality
  wins). The option `english` sets `en-US`.
- Not supported: bookmarks and word-boundary events (logged once), voice priorities between several voices (the value
  is stored, not applied), Personal Voice (needs an authorization prompt Wine can't show).

## Checking it
- `gamey start <bottle> --debug tts-log` logs each spoken text, the voice, and how much audio it produced
  (`WINEDEBUG=+msttsengine,+sapi`).
- A probe program that lists the voices, renders a sentence into memory (and a WAV), and checks rate, volume, async
  speech, `GetStatus` and purge is a good first test in a new bottle.
