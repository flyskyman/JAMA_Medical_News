# JAMA Medical News -- Episode Downloader

Native Windows app (.NET 8 WinForms) that lists every JAMA Medical News
episode and, for each one you pick, produces:

- the original **MP3** file **with the transcript embedded as an ID3v2
  USLT (lyrics) frame** -- one self-contained file
- a companion **HTML** page with the audio player + transcript,
  **karaoke-style sentence-by-sentence highlighting** synced to the
  audio playback

## How the transcript is made

The app does **NOT** scrape AMA EdHub anymore -- EdHub's transcript is
itself auto-generated ASR (the page literally says
`[Automatically generated]`), and the page exposes no per-segment
timestamps, so estimated sync was inaccurate.

Instead the app runs **OpenAI Whisper locally** (via the Whisper.net
binding to whisper.cpp) on the downloaded MP3. This gives:

- transcript of the same auto-generated-ASR quality
- precise per-segment start / end timestamps for the karaoke sync
- zero browser / Cloudflare / cookie dance -- nothing fancy at runtime

Model used: **ggml-base.en** (142 MB, downloaded once during `setup.bat`).
Transcription speed: roughly **3-5x real-time** on a modern CPU
(a 6 min episode finishes in ~20 s).

## Setup (one time)

Double-click **setup.bat**. It:

1. Verifies the .NET 8 SDK is installed (offers winget install if missing).
2. Restores NuGet packages and publishes a single-file
   **JamaDownloader.exe** into this folder.
3. Pre-downloads the Whisper model (`ggml-base.en.bin`, 142 MB) to
   `%LocalAppData%\JamaDownloader\models\`.
4. Drops a **"JAMA Medical News"** shortcut on the Desktop.

## Daily use

Double-click the Desktop shortcut (or `JamaDownloader.exe`). The app:

1. Pulls the JAMA Medical News RSS feed and lists every episode.
2. Pick output folder.
3. Select one or more episodes.
4. Click **Download selected**. The flow is:
   - MP3 downloaded from Libsyn.
   - Whisper runs locally on the MP3 (~20 s for a 6 min show).
   - Transcript written into the MP3 as an ID3v2 USLT (lyrics) frame
     plus standard title / album / year / source tags.
   - Companion `<slug>.html` is written with precise segment-synced
     highlighting -- click any sentence to seek to it.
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
  automatically on first download. Or grab the file by hand from
  https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin
  and put it at `%LocalAppData%\JamaDownloader\models\ggml-base.en.bin`
- **Whisper is too slow** -- swap the model URL in `setup.bat` to
  `ggml-tiny.en.bin` (75 MB, ~3x faster but slightly worse on medical
  jargon) or `ggml-small.en.bin` (466 MB, slower but more accurate).
