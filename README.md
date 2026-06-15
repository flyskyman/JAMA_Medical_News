# JAMA Medical News -- Episode Downloader

Native Windows app (.NET 8 WinForms) that lists every JAMA Medical News
episode and, for each one you pick, produces:

- the original **MP3** file **with the transcript embedded as an ID3v2
  USLT (lyrics) frame** -- one self-contained file
- a companion **HTML** page with the audio player + transcript,
  **karaoke-style word-by-word highlighting** synced to the audio playback,
  with speaker turns, names, and colored avatars

## How the transcript is made

Everything runs **locally with OpenAI Whisper** (via the Whisper.net binding
to whisper.cpp) on the downloaded MP3 -- there is **no browser, no AMA EdHub
scrape, no Cloudflare / cookie dance** at any point.

The key is Whisper's **token-level timestamps** (`WithTokenTimestamps()`): the
transcript text and the timing come from the *same* source, so the karaoke
highlight is aligned by construction -- no fragile cross-transcript alignment.

- per-**word** start / end times drive the highlight
- adjacent sub-word tokens are merged into words; `[Music]`-style tags dropped
- **speaker turns** are split on Whisper's `>>` markers; **host/guest names**
  are extracted heuristically from the intro ("I'm <Name>", "joined by <Name>",
  "Staff writer <Name>"). Names are best-effort, not guaranteed. Episodes with
  no dialogue cue render as a clean single-narrator page.

**Model:** default **ggml-small.en** (~466 MB, downloaded once during
`setup.bat`), giving good accuracy on medical terms. You can switch the model
(tiny / base / small / medium `.en`) from the **Model** dropdown in the app --
smaller is much faster, larger is more accurate. Missing models download on
demand on first use.

## Setup (one time)

Double-click **setup.bat**. It:

1. Verifies the .NET 8 SDK is installed (offers winget install if missing).
2. Restores NuGet packages and publishes a single-file
   **JamaDownloader.exe** into this folder.
3. Pre-downloads the Whisper model (`ggml-small.en.bin`, ~466 MB) to
   `%LocalAppData%\JamaDownloader\models\`.
4. Drops a **"JAMA Medical News"** shortcut on the Desktop.

## Daily use

Double-click the Desktop shortcut (or `JamaDownloader.exe`). The app:

1. Pulls the JAMA Medical News RSS feed and lists every episode.
   Use the **filter box** to find one by title.
2. Pick output folder, and (optionally) a Whisper **Model** from the dropdown.
3. Select one or more episodes.
4. Click **Download selected**. The flow is:
   - MP3 downloaded from Libsyn (to a `.part` temp, moved into place on success).
   - Whisper runs locally on the MP3, producing word-level timestamps.
   - Speakers/turns/names are inferred from the transcript.
   - Transcript written into the MP3 as an ID3v2 USLT (lyrics) frame
     plus standard title / album / year / source tags.
   - Companion `<slug>.html` is written with word-synced highlighting --
     click any word to seek to it.
5. HTML opens automatically when done.

## Where the transcript shows up after embedding

| Player                                | What you see                              |
|---------------------------------------|-------------------------------------------|
| Apple Music / Apple Podcasts          | "Lyrics" pane                             |
| VLC                                   | Tools -> Track Synchronization            |
| foobar2000 / MusicBee / Groove        | Lyrics view                               |
| Audacity / mp3tag                     | USLT / Lyrics frame in metadata editor    |

## Files in this folder after setup

```
JAMA_Medical_News/
  JamaDownloader.exe       <- the app, double-click to run
  setup.bat                <- one-time installer (rebuilds + downloads model)
  run.bat                  <- legacy launcher (forwards to JamaDownloader.exe)
  JamaDownloader/          <- C# source (only needed for re-builds)
  README.md
  <downloaded episodes>.mp3
  <downloaded episodes>.html
```

## Troubleshooting

- **`dotnet` not found** -- re-run `setup.bat` (auto-installs via winget)
  or grab it manually from https://dotnet.microsoft.com/download/dotnet/8.0
- **Whisper model download failed during setup** -- the app retries
  automatically on first use. Or grab the file by hand from
  https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin
  and put it at `%LocalAppData%\JamaDownloader\models\ggml-small.en.bin`
- **Whisper is too slow** -- pick a smaller **Model** in the app's dropdown:
  `base.en` or `tiny.en` are several times faster (slightly worse on medical
  jargon). `medium.en` is the most accurate but slowest.
