using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Whisper.net;

namespace JamaDownloader;

/// <summary>
/// Runs OpenAI Whisper locally (via whisper.cpp through the Whisper.net binding)
/// to transcribe the downloaded MP3. Returns the joined text plus per-segment
/// cues (start/end seconds + text) used to drive precise audio sync in the HTML.
/// </summary>
public static class WhisperTranscriber
{
    public sealed record Cue(double Start, double End, string Text);
    public sealed record Result(string Text, IReadOnlyList<Cue> Cues);

    private const string ModelFileName = "ggml-base.en.bin";
    private const string ModelDownloadUrl =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin";

    public static string GetModelPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JamaDownloader", "models");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, ModelFileName);
    }

    /// <summary>
    /// Ensures the Whisper model is on disk. Downloads it on first use (~142 MB).
    /// </summary>
    public static async Task EnsureModelAsync(
        HttpClient http, Action<string> log, IProgress<double>? progress,
        CancellationToken ct)
    {
        var modelPath = GetModelPath();
        if (File.Exists(modelPath) && new FileInfo(modelPath).Length > 100_000_000)
            return;

        log($"Downloading Whisper model (one-time, ~142 MB) -> {ModelFileName}");
        var tmp = modelPath + ".part";
        using var resp = await http.GetAsync(ModelDownloadUrl,
            HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? -1L;
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write,
            FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long copied = 0;
        int n;
        while ((n = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            copied += n;
            if (total > 0) progress?.Report((double)copied / total);
        }
        await dst.FlushAsync(ct).ConfigureAwait(false);
        dst.Close();
        File.Move(tmp, modelPath, overwrite: true);
        log($"Model saved ({new FileInfo(modelPath).Length / 1024 / 1024} MB).");
    }

    /// <summary>
    /// Transcribes an MP3 with Whisper, producing joined text + timed segments.
    /// </summary>
    public static async Task<Result> TranscribeAsync(
        string mp3Path, Action<string> log, CancellationToken ct)
    {
        var modelPath = GetModelPath();
        if (!File.Exists(modelPath))
            throw new InvalidOperationException("Whisper model file is missing -- run setup again.");

        log("Decoding MP3 -> 16kHz mono PCM ...");
        using var wavStream = DecodeMp3To16kMonoWav(mp3Path);

        log("Loading Whisper model ...");
        using var factory = WhisperFactory.FromPath(modelPath);
        // Force Whisper to output near-word-level segments (~1 word each)
        // by splitting on word boundaries and capping segment length. Each
        // tiny segment carries an accurate start/end time -- much better than
        // interpolating positions inside a 30-second segment.
        await using var processor = factory.CreateBuilder()
            .WithLanguage("en")
            .WithThreads(Math.Max(2, Environment.ProcessorCount - 1))
            // Cap each Whisper segment to ~15 chars so we get ~2-4 words per
            // segment with their own start/end times instead of 30s blocks.
            .WithMaxSegmentLength(15)
            .Build();

        log("Running Whisper transcription (this can take ~20 s for a 6 min episode) ...");
        var cues = new List<Cue>();
        var sb = new StringBuilder();
        await foreach (var seg in processor.ProcessAsync(wavStream, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var text = (seg.Text ?? "").Trim();
            if (text.Length == 0) continue;
            cues.Add(new Cue(seg.Start.TotalSeconds, seg.End.TotalSeconds, text));
            sb.AppendLine(text);
        }
        log($"Whisper produced {cues.Count} segments, {sb.Length} chars.");
        return new Result(sb.ToString().Trim(), cues);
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

    /// <summary>Serializes the cues array as JSON for embedding in the HTML.</summary>
    public static string CuesToJson(IReadOnlyList<Cue> cues)
    {
        var sb = new StringBuilder();
        sb.Append('[');
        bool first = true;
        foreach (var c in cues)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"start\":").Append(c.Start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(",\"end\":").Append(c.End.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(",\"text\":\"");
            foreach (var ch in c.Text)
            {
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.AppendFormat("\\u{0:x4}", (int)ch);
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append("\"}");
        }
        sb.Append(']');
        return sb.ToString();
    }
}
