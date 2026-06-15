using System;
using System.Globalization;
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
        return slug.Length == 0 ? "episode" : slug[..Math.Min(80, slug.Length)];
    }

    public static string BuildHtml(Episode ep, string mp3FileName, SpeakerLabeler.Transcript t)
    {
        string Esc(string s) => WebUtility.HtmlEncode(s);
        var body = new StringBuilder();
        var cues = new StringBuilder("[");
        int wi = 0;
        int prevSpeaker = -1;
        bool dialogue = t.Mode == SpeakerLabeler.Mode.Dialogue;

        foreach (var turn in t.Turns)
        {
            var sp = dialogue ? t.Speakers[turn.SpeakerIdx] : null;
            string colorCls = sp is null ? "" : " s" + sp.ColorIdx;

            body.Append("<div class=\"turn").Append(colorCls).Append("\">");
            if (sp is not null && turn.SpeakerIdx != prevSpeaker)
            {
                body.Append("<div class=\"who\"><span class=\"avatar a")
                    .Append(sp.ColorIdx).Append("\">").Append(Esc(sp.Initials))
                    .Append("</span><span class=\"name\">").Append(Esc(sp.Name)).Append("</span></div>");
            }
            body.Append("<p class=\"line\">");
            foreach (var w in turn.Words)
            {
                if (wi > 0) cues.Append(',');
                cues.Append("{\"s\":").Append(w.Start.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append(",\"e\":").Append(w.End.ToString("0.###", CultureInfo.InvariantCulture)).Append('}');
                body.Append("<span class=\"w\" data-i=\"").Append(wi).Append("\">")
                    .Append(Esc(w.Text)).Append("</span> ");
                wi++;
            }
            body.Append("</p></div>");
            if (dialogue) prevSpeaker = turn.SpeakerIdx;
        }
        cues.Append(']');

        string pub = ep.PubDate?.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture) ?? "";
        string meta = string.Join(" · ", new[] { "JAMA Medical News", pub, ep.Duration, $"{wi} words" }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(Esc));

        return Template
            .Replace("__TITLE__", Esc(ep.Title))
            .Replace("__META__", meta)
            .Replace("__MP3__", Esc(mp3FileName))
            .Replace("__BODY__", body.ToString())
            .Replace("__CUES__", cues.ToString());
    }

    private const string Template = """
<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>__TITLE__ — JAMA Medical News</title>
<style>
 :root{--bg:#fbfbfa;--fg:#1a1d21;--muted:#6b7280;--rule:#e5e7eb;--accent:#9a1b2f;
   --hl:#fde68a;--hl-fg:#1a1d21;--s0:#0550ae;--s1:#116329;}
 @media (prefers-color-scheme:dark){:root{--bg:#0e1116;--fg:#e6e8eb;--muted:#9aa3ad;
   --rule:#232a33;--accent:#ff6b81;--hl:#7a5cff55;--hl-fg:#fff;--s0:#79c0ff;--s1:#7ce38b;}}
 *{box-sizing:border-box}html{scroll-behavior:smooth}
 body{margin:0;background:var(--bg);color:var(--fg);
   font-family:"Charter","Iowan Old Style","Georgia",ui-serif,serif;line-height:1.75;font-size:1.16rem}
 .wrap{max-width:720px;margin:0 auto;padding:0 1.25rem 6rem}
 header{padding:2.6rem 0 1rem}
 .kicker{font-family:ui-sans-serif,"Segoe UI",system-ui,sans-serif;font-size:.72rem;
   letter-spacing:.14em;text-transform:uppercase;color:var(--accent);font-weight:700;margin-bottom:.6rem}
 h1{font-size:2.05rem;line-height:1.18;margin:.1rem 0 .7rem;letter-spacing:-.01em}
 .meta{font-family:ui-sans-serif,system-ui,sans-serif;font-size:.86rem;color:var(--muted)}
 .player{position:sticky;top:0;z-index:10;background:var(--bg);padding:.7rem 0 .9rem;
   border-bottom:1px solid var(--rule);margin-bottom:1.6rem}
 .player audio{width:100%;height:40px;display:block}
 .progress{height:3px;background:var(--rule);border-radius:2px;margin-top:.55rem;overflow:hidden}
 .progress>i{display:block;height:100%;width:0;background:var(--accent);transition:width .2s linear}
 .turn{margin:0 0 1.4rem}
 .who{display:flex;align-items:center;gap:.55rem;margin:0 0 .5rem;
   font-family:ui-sans-serif,system-ui,sans-serif}
 .avatar{display:inline-flex;align-items:center;justify-content:center;width:30px;height:30px;
   border-radius:50%;color:#fff;font-size:.78rem;font-weight:700;flex:0 0 auto}
 .avatar.a0{background:var(--s0)}.avatar.a1{background:var(--s1)}
 .name{font-weight:600;font-size:.95rem}
 .turn.s0 .name{color:var(--s0)}.turn.s1 .name{color:var(--s1)}
 .line{margin:0}
 .w{cursor:pointer;border-radius:4px;padding:.5px 1px;transition:background .12s,color .12s}
 .w:hover{background:var(--rule)}
 .w.active{background:var(--hl);color:var(--hl-fg);box-shadow:0 0 0 3px var(--hl)}
 .w.future{color:color-mix(in srgb,var(--fg) 60%,transparent)}
 footer{margin-top:2.5rem;padding-top:1.2rem;border-top:1px solid var(--rule);
   font-family:ui-sans-serif,system-ui,sans-serif;font-size:.8rem;color:var(--muted)}
</style></head><body><div class="wrap">
<header><div class="kicker">JAMA Medical News</div><h1>__TITLE__</h1>
<div class="meta">__META__</div></header>
<div class="player"><audio id="p" controls preload="metadata" src="__MP3__"></audio>
<div class="progress"><i id="bar"></i></div></div>
<div class="transcript" id="t">__BODY__</div>
<footer>Transcript &amp; word-level sync generated locally with OpenAI Whisper. Click any word to jump.</footer>
</div><script>
const cues=__CUES__;
const A=document.getElementById('p'),W=[...document.querySelectorAll('.w')],BAR=document.getElementById('bar');
W.forEach((el,i)=>el.onclick=()=>{A.currentTime=cues[i].s;A.play();});
W.forEach(el=>el.classList.add('future'));
let last=-1;
function frame(){
  const t=A.currentTime;
  if(A.duration)BAR.style.width=(100*t/A.duration)+'%';
  let k=-1;
  for(let i=0;i<cues.length;i++){
    const e=cues[i].e>cues[i].s?cues[i].e:(cues[i+1]?cues[i+1].s:1e9);
    if(t>=cues[i].s&&t<e){k=i;break;}
    if(t>=cues[i].s)k=i;
  }
  if(k!==last){
    if(last>=0&&W[last])W[last].classList.remove('active');
    for(let i=0;i<W.length;i++)W[i].classList.toggle('future',i>k);
    if(k>=0&&W[k]){
      W[k].classList.add('active');
      const r=W[k].getBoundingClientRect();
      if(r.top<110||r.bottom>innerHeight-60)W[k].scrollIntoView({block:'center',behavior:'smooth'});
    }
    last=k;
  }
  requestAnimationFrame(frame);
}
requestAnimationFrame(frame);
</script></body></html>
""";
}
