using System;
using System.IO;

namespace JamaDownloader;

/// <summary>
/// Writes ID3v2 tags into an MP3 file using TagLibSharp.
/// The transcript goes into the USLT (Unsynchronized Lyrics/Text) frame --
/// the ID3 standard slot for lyrics-style text. Players that show lyrics
/// (Apple Music, Apple Podcasts, VLC, foobar2000, MusicBee, etc.) will
/// display the transcript inline with the audio.
/// </summary>
public static class Mp3Tagger
{
    public static void EmbedMetadata(string mp3Path, Episode ep, string transcript, Action<string> log)
    {
        try
        {
            using var file = TagLib.File.Create(mp3Path);
            file.Tag.Title = ep.Title;
            file.Tag.Album = "JAMA Medical News";
            file.Tag.AlbumArtists = new[] { "JAMA Network" };
            file.Tag.Performers = new[] { "JAMA Network" };
            file.Tag.Genres = new[] { "Podcast" };
            if (ep.PubDate.HasValue)
                file.Tag.Year = (uint)ep.PubDate.Value.Year;
            file.Tag.Comment = $"Source: {ep.ArticleUrl}";

            // The headline: transcript embedded as lyrics (ID3v2 USLT frame).
            if (!string.IsNullOrWhiteSpace(transcript))
                file.Tag.Lyrics = transcript;

            file.Save();
            log($"ID3 tags written (transcript = {transcript.Length} chars in USLT/Lyrics frame).");
        }
        catch (Exception ex)
        {
            log($"WARN: failed to write ID3 tags: {ex.Message}");
        }
    }
}
