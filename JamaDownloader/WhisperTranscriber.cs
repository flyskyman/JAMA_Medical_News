using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Whisper.net;

namespace JamaDownloader;

/// <summary>
/// Runs OpenAI Whisper locally (via whisper.cpp through the Whisper.net binding)
/// to transcribe the downloaded MP3. Returns joined plain text plus per-word
/// timestamps produced by Whisper's token-level timestamp feature.
/// </summary>
public static class WhisperTranscriber
{
    public sealed record Result(string PlainText, IReadOnlyList<Word> Words);

    public static readonly string[] ModelChoices = { "tiny.en", "base.en", "small.en", "medium.en" };
    public const string DefaultModel = "small.en";

    public static string GetModelPath(string modelName)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JamaDownloader", "models");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"ggml-{modelName}.bin");
    }

    /// <summary>
    /// Ensures the Whisper model is on disk. Downloads it on first use.
    /// </summary>
    public static async Task EnsureModelAsync(HttpClient http, string modelName,
        Action<string> log, IProgress<double>? progress, CancellationToken ct)
    {
        var modelPath = GetModelPath(modelName);
        if (File.Exists(modelPath) && new FileInfo(modelPath).Length > 10_000_000) return;

        var url = $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{modelName}.bin";
        log($"Downloading Whisper model {modelName} (one-time) ...");
        var tmp = modelPath + ".part";
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? -1L;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long copied = 0; int n;
            while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                copied += n;
                if (total > 0) progress?.Report((double)copied / total);
            }
        }
        File.Move(tmp, modelPath, overwrite: true);
        log($"Model saved ({new FileInfo(modelPath).Length / 1024 / 1024} MB).");
    }

    /// <summary>
    /// Transcribes an MP3 with Whisper using token-level timestamps,
    /// producing joined plain text and a list of timed Word objects.
    /// </summary>
    public static async Task<Result> TranscribeAsync(string mp3Path, string modelName,
        Action<string> log, CancellationToken ct)
    {
        var modelPath = GetModelPath(modelName);
        if (!File.Exists(modelPath))
            throw new InvalidOperationException($"Whisper model {modelName} is missing.");

        log("Decoding MP3 -> 16kHz mono PCM ...");
        using var wavStream = DecodeMp3To16kMonoWav(mp3Path);

        log($"Loading Whisper model {modelName} ...");
        using var factory = WhisperFactory.FromPath(modelPath);
        await using var processor = factory.CreateBuilder()
            .WithLanguage("en")
            .WithThreads(Math.Max(2, Environment.ProcessorCount - 1))
            .WithTokenTimestamps()
            .Build();

        log("Running Whisper transcription ...");
        var raw = new List<RawToken>();
        await foreach (var seg in processor.ProcessAsync(wavStream, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var tk in seg.Tokens)
                raw.Add(new RawToken(tk.Text ?? "", tk.Start, tk.End));
        }

        var words = WordMerge.MergeTokensToWords(raw);
        var plain = string.Join(" ", words.Select(w => w.Text));
        log($"Whisper produced {words.Count} timed words.");
        return new Result(plain, words);
    }

    /// <summary>
    /// Decodes an MP3 into a 16 kHz mono 16-bit PCM WAV stream suitable for
    /// Whisper.net. Returns a seekable MemoryStream positioned at offset 0.
    /// </summary>
    private static MemoryStream DecodeMp3To16kMonoWav(string mp3Path)
    {
        using var reader = new AudioFileReader(mp3Path);   // handles MP3 + others
        ISampleProvider source = reader;

        // Stereo -> mono if needed
        if (source.WaveFormat.Channels == 2)
            source = new StereoToMonoSampleProvider(source) { LeftVolume = 0.5f, RightVolume = 0.5f };

        // Resample to 16 kHz if needed
        if (source.WaveFormat.SampleRate != 16000)
            source = new WdlResamplingSampleProvider(source, 16000);

        var pcm16 = new SampleToWaveProvider16(source);
        var ms = new MemoryStream();
        WaveFileWriter.WriteWavFileToStream(ms, pcm16);
        ms.Position = 0;
        return ms;
    }
}
