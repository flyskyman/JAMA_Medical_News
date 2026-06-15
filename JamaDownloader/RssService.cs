using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace JamaDownloader;

public static class RssService
{
    private const string RssUrl = "https://jamamedicalnews.libsyn.com/rss";
    private static readonly XNamespace ItunesNs = "http://www.itunes.com/dtds/podcast-1.0.dtd";

    public static async Task<IReadOnlyList<Episode>> FetchEpisodesAsync(
        HttpClient http, CancellationToken ct = default)
    {
        var xml = await http.GetStringAsync(RssUrl, ct).ConfigureAwait(false);
        var doc = XDocument.Parse(xml);
        var items = doc.Descendants("item");

        var list = new List<Episode>();
        foreach (var item in items)
        {
            var title = item.Element("title")?.Value?.Trim() ?? "(untitled)";
            var link = item.Element("link")?.Value?.Trim() ?? "";
            var enc = item.Element("enclosure");
            var mp3 = enc?.Attribute("url")?.Value ?? "";
            var pubRaw = item.Element("pubDate")?.Value?.Trim() ?? "";
            DateTimeOffset? pub = null;
            if (DateTimeOffset.TryParseExact(
                pubRaw,
                new[] { "ddd, dd MMM yyyy HH:mm:ss zzz", "ddd, dd MMM yyyy HH:mm:ss 'GMT'" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var pubVal))
            {
                pub = pubVal;
            }
            else if (DateTimeOffset.TryParse(pubRaw, CultureInfo.InvariantCulture,
                         DateTimeStyles.None, out pubVal))
            {
                pub = pubVal;
            }
            var duration = item.Element(ItunesNs + "duration")?.Value?.Trim() ?? "";
            var desc = item.Element("description")?.Value?.Trim() ?? "";

            if (!string.IsNullOrEmpty(mp3))
                list.Add(new Episode(title, link, mp3, pub, duration, desc));
        }
        return list;
    }

    public static async Task DownloadMp3Async(HttpClient http, string url, string outPath,
        IProgress<double>? progress, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? -1L;

        // Download to a temp file and move into place only on success, so a
        // cancelled/failed download never leaves a truncated .mp3 that the
        // "already exists" check would later mistake for a complete file.
        var tmp = outPath + ".part";
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write,
                FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long copied = 0;
                int n;
                while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    copied += n;
                    if (total > 0) progress?.Report((double)copied / total);
                }
            }
            File.Move(tmp, outPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }
}
