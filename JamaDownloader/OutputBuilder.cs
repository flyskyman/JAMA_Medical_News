using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace JamaDownloader;

public static class OutputBuilder
{
    public static string Slugify(string s)
    {
        var cleaned = Regex.Replace(s, @"[^\w\s-]", "").Trim();
        var slug = Regex.Replace(cleaned, @"[\s_-]+", "_");
        return slug.Length == 0 ? "episode" : slug.Substring(0, Math.Min(80, slug.Length));
    }

    public static string BuildHtml(Episode ep, string mp3FileName, List<Aligner.AlignedSentence> aligned)
    {
        var pubStr = ep.PubDate?.ToString("MMMM d, yyyy") ?? "";
        var durationStr = string.IsNullOrEmpty(ep.Duration) ? "" : $" &middot; {WebUtility.HtmlEncode(ep.Duration)}";

        // Group consecutive sentences with the same speaker into <p class="turn">
        var sb = new StringBuilder();
        var distinctSpeakers = aligned.Select(a => a.Speaker).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        string speakerA = distinctSpeakers.ElementAtOrDefault(0) ?? "";
        string speakerB = distinctSpeakers.ElementAtOrDefault(1) ?? "";

        if (aligned.Count > 0)
        {
            int idx = 0;
            int i = 0;
            while (i < aligned.Count)
            {
                int j = i;
                var sp = aligned[i].Speaker;
                while (j < aligned.Count && aligned[j].Speaker == sp) j++;

                bool isA = sp == speakerA;
                var cls = isA ? "turn turn-a" : "turn turn-b";
                var spkCls = isA ? "speaker speaker-a" : "speaker speaker-b";

                sb.Append("    <p class=\"").Append(cls).Append("\">");
                if (!string.IsNullOrEmpty(sp))
                    sb.Append("<span class=\"").Append(spkCls).Append("\">")
                      .Append(WebUtility.HtmlEncode(sp)).Append(":</span> ");

                for (int k = i; k < j; k++)
                {
                    var s = aligned[k];
                    sb.Append("<span class=\"sent\" data-i=\"").Append(idx)
                      .Append("\" data-start=\"")
                      .Append(s.Start.ToString("0.###", CultureInfo.InvariantCulture))
                      .Append("\">");
                    sb.Append(WebUtility.HtmlEncode(s.Text));
                    sb.Append("</span> ");
                    idx++;
                }
                sb.AppendLine("</p>");
                i = j;
            }
        }

        var transcriptHtml = sb.ToString();

        // Per-sentence cues JSON for the karaoke JS
        var cuesJsLiteral = "[]";
        if (aligned.Count > 0)
        {
            var jsb = new StringBuilder();
            jsb.Append('[');
            for (int k = 0; k < aligned.Count; k++)
            {
                if (k > 0) jsb.Append(',');
                jsb.Append("{\"start\":").Append(aligned[k].Start.ToString("0.###", CultureInfo.InvariantCulture));
                jsb.Append(",\"end\":").Append(aligned[k].End.ToString("0.###", CultureInfo.InvariantCulture));
                jsb.Append('}');
            }
            jsb.Append(']');
            cuesJsLiteral = jsb.ToString();
        }

        var speakerNote = (speakerA.Length > 0 && speakerB.Length > 0)
            ? $"speakers from EdHub transcript ({WebUtility.HtmlEncode(speakerA)} = blue, {WebUtility.HtmlEncode(speakerB)} = green); timestamps aligned to local Whisper"
            : "transcript from EdHub; timestamps aligned to local Whisper";

        return $@"<!doctype html>
<html lang=""en"">
<head>
  <meta charset=""utf-8"" />
  <title>{WebUtility.HtmlEncode(ep.Title)} -- JAMA Medical News</title>
  <style>
    :root {{ color-scheme: light dark; }}
    body {{
      font-family: -apple-system, BlinkMacSystemFont, ""Segoe UI"", Helvetica, Arial, sans-serif;
      max-width: 800px; margin: 2rem auto; padding: 0 1rem; line-height: 1.65;
      color: #1f2328; background: #fafbfc;
    }}
    h1 {{ font-size: 1.6rem; margin-bottom: 0.3rem; }}
    .meta {{ color: #57606a; font-size: 0.95rem; margin-bottom: 1.25rem; }}
    audio {{
      width: 100%; margin: 0.5rem 0 1.5rem;
      position: sticky; top: 0; z-index: 5;
      background: inherit; padding: 0.5rem 0;
    }}
    .transcript {{ font-size: 1.05rem; }}
    .turn {{ margin: 0 0 1.1rem; }}
    .speaker {{ font-weight: 600; }}
    .speaker-a {{ color: #0550ae; }}
    .speaker-b {{ color: #116329; }}
    .sent {{
      transition: background-color 0.15s ease, color 0.15s ease;
      border-radius: 3px;
      padding: 1px 3px;
      cursor: pointer;
    }}
    .sent:hover {{ background: #fff3c4; }}
    .sent.active {{
      background: #ffe89a;
      color: #1a1a1a;
      box-shadow: 0 0 0 2px #ffe89a;
    }}
    .badge {{
      display: inline-block; font-size: 0.75rem; padding: 2px 8px;
      border-radius: 10px; background: #ddf4ff; color: #0550ae;
      margin-left: 0.5rem; vertical-align: middle;
    }}
    .source-links a {{ color: #0969da; }}
    .source-links .note {{ color: #8b949e; font-size: 0.85rem; }}
    hr {{ border: none; border-top: 1px solid #d0d7de; margin: 2rem 0 1rem; }}
    @media (prefers-color-scheme: dark) {{
      body {{ background: #0d1117; color: #c9d1d9; }}
      .meta {{ color: #8b949e; }}
      audio {{ background: #0d1117; }}
      .source-links a {{ color: #58a6ff; }}
      hr {{ border-top-color: #30363d; }}
      .sent.active {{ background: #6f5d00; color: #fffae6; box-shadow: 0 0 0 2px #6f5d00; }}
      .sent:hover {{ background: #4a4000; }}
      .badge {{ background: #033a6b; color: #79c0ff; }}
      .speaker-a {{ color: #79c0ff; }}
      .speaker-b {{ color: #7ce38b; }}
    }}
  </style>
</head>
<body>
  <h1>{WebUtility.HtmlEncode(ep.Title)}</h1>
  <div class=""meta"">JAMA Medical News &middot; {WebUtility.HtmlEncode(pubStr)}{durationStr}<span class=""badge"">{aligned.Count} sentences, sync via Whisper</span></div>

  <audio id=""player"" controls preload=""metadata"" src=""{WebUtility.HtmlEncode(mp3FileName)}"">
    Your browser doesn't support the audio tag.
    <a href=""{WebUtility.HtmlEncode(mp3FileName)}"">Download the MP3</a>.
  </audio>

  <div class=""source-links"">
    <strong>Sources:</strong>
    <a href=""{WebUtility.HtmlEncode(ep.EdHubUrl)}"" target=""_blank"" rel=""noopener"">AMA EdHub episode page</a>
    <br><span class=""note"">{speakerNote}.</span>
  </div>

  <hr>

  <h2>Transcript</h2>
  <div class=""transcript"" id=""transcript"">
{transcriptHtml}
  </div>

  <script>
  (() => {{
    const audio = document.getElementById('player');
    const sents = [...document.querySelectorAll('.sent')];
    const cues = {cuesJsLiteral};

    sents.forEach((el, i) => {{
      el.addEventListener('click', () => {{
        if (cues[i]) {{
          audio.currentTime = cues[i].start;
          audio.play();
        }}
      }});
    }});

    function update() {{
      const t = audio.currentTime;
      let activeIdx = -1;
      for (let i = 0; i < cues.length; i++) {{
        const c = cues[i];
        const e = (c.end != null) ? c.end : (cues[i+1] ? cues[i+1].start : Infinity);
        if (t >= c.start && t < e) {{ activeIdx = i; break; }}
      }}
      sents.forEach(el => el.classList.remove('active'));
      if (activeIdx >= 0 && sents[activeIdx]) {{
        sents[activeIdx].classList.add('active');
        const r = sents[activeIdx].getBoundingClientRect();
        if (r.top < 100 || r.bottom > window.innerHeight - 40) {{
          sents[activeIdx].scrollIntoView({{ block: 'center', behavior: 'smooth' }});
        }}
      }}
    }}

    audio.addEventListener('timeupdate', update);
    audio.addEventListener('seeked', update);
  }})();
  </script>
</body>
</html>
";
    }
}
