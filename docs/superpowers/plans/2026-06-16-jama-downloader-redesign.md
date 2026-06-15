# JamaDownloader Redesign Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the fragile EdHub+Whisper hybrid with a self-contained pure-Whisper pipeline that produces word-level audio sync, heuristic speaker turns/names with avatars, a redesigned HTML page, and no Cloudflare — plus in-place WinForms polish.

**Architecture:** RSS → download MP3 → Whisper with `WithTokenTimestamps()` → merge tokens into timed words → `SpeakerLabeler` builds speaker turns/names (mono/dialogue adaptive) → embed ID3 lyrics → render redesigned HTML. EdHub/WebView2/cross-transcript alignment are deleted.

**Tech Stack:** .NET 8 WinForms, Whisper.net 1.7.4 (token timestamps), NAudio, TagLibSharp, xUnit.

**Decoupling note:** The pure domain logic lives in dependency-free files — `Word.cs` (token→word merge), `SpeakerLabeler.cs`, `OutputBuilder.cs`, `Episode.cs`. The test project **links these source files directly** (no `ProjectReference`), so unit tests build and run independently of `MainForm`/Whisper/WinForms. This keeps every commit green even while the integration layer is mid-rewrite.

---

## File Structure

- `JamaDownloader/Word.cs` — CREATE: pure `RawToken`/`Word` types + `WordMerge.MergeTokensToWords` (no Whisper/WinForms deps).
- `JamaDownloader/WhisperTranscriber.cs` — MODIFY: token-timestamp transcription (uses `WordMerge`), per-model download. Keeps `DecodeMp3To16kMonoWav`.
- `JamaDownloader/SpeakerLabeler.cs` — CREATE: turns, mono/dialogue detection, name extraction, mono paragraph splitting (pure).
- `JamaDownloader/OutputBuilder.cs` — MODIFY: rewrite `BuildHtml` for the new design (pure).
- `JamaDownloader/Mp3Tagger.cs` — unchanged (already takes a plain string).
- `JamaDownloader/MainForm.cs` — MODIFY: simplify pipeline, model selector, UI polish, drop debug dump.
- `JamaDownloader/JamaDownloader.csproj` — MODIFY: remove WebView2 reference.
- `JamaDownloader/TranscriptScraper.cs`, `Aligner.cs`, `TranscriptResult.cs` — DELETE.
- `setup.bat`, `README.md` — MODIFY.
- `JamaDownloader.Tests/` — CREATE: xUnit project that links the pure files.

---

## Task 1: Create xUnit test project (links pure files)

**Files:**
- Create: `JamaDownloader.Tests/JamaDownloader.Tests.csproj`
- Create: `JamaDownloader.Tests/SmokeTest.cs`

- [ ] **Step 1: Create the test project file**

`JamaDownloader.Tests/JamaDownloader.Tests.csproj` — note: it **compiles linked source files**, not a project reference, so it never depends on `MainForm`/WinForms/Whisper:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <IsPackable>false</IsPackable>
    <RootNamespace>JamaDownloader.Tests</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.11.1" />
    <PackageReference Include="xunit" Version="2.9.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2" />
  </ItemGroup>
  <!-- Pure domain files linked in as they are created (Tasks 2, 4, 5). -->
  <ItemGroup>
    <Compile Include="..\JamaDownloader\Episode.cs" Link="src\Episode.cs" />
  </ItemGroup>
</Project>
```

- [ ] **Step 2: Add a smoke test**

`JamaDownloader.Tests/SmokeTest.cs`:

```csharp
namespace JamaDownloader.Tests;

public class SmokeTest
{
    [Fact]
    public void HarnessRuns() => Assert.True(true);
}
```

- [ ] **Step 3: Run to verify the harness works**

Run: `dotnet test JamaDownloader.Tests/JamaDownloader.Tests.csproj`
Expected: PASS (1 passing).

- [ ] **Step 4: Commit**

```bash
git add JamaDownloader.Tests
git commit -m "test: add xUnit test project linking pure domain files"
```

---

## Task 2: Token→word merge (pure, TDD)

**Files:**
- Create: `JamaDownloader/Word.cs`
- Modify: `JamaDownloader.Tests/JamaDownloader.Tests.csproj` (link `Word.cs`)
- Create: `JamaDownloader.Tests/WordMergeTests.cs`

- [ ] **Step 1: Write the failing tests**

`JamaDownloader.Tests/WordMergeTests.cs`:

```csharp
using JamaDownloader;
using static JamaDownloader.WordMerge;

namespace JamaDownloader.Tests;

public class WordMergeTests
{
    private static RawToken T(string text, long start, long end) => new(text, start, end);

    [Fact]
    public void MergesSubwordTokensIntoOneWord()
    {
        var w = MergeTokensToWords(new[] { T(" Net", 300, 330), T("work", 330, 360) });
        Assert.Single(w);
        Assert.Equal("Network", w[0].Text);
        Assert.Equal(3.0, w[0].Start, 3);
        Assert.Equal(3.6, w[0].End, 3);
    }

    [Fact]
    public void MergesTrailingPunctuationIntoWord()
    {
        var w = MergeTokensToWords(new[] { T(" Network", 300, 360), T(",", 360, 370) });
        Assert.Single(w);
        Assert.Equal("Network,", w[0].Text);
    }

    [Fact]
    public void TurnMarkerSetsTurnBreakOnNextWord()
    {
        var w = MergeTokensToWords(new[] { T(" Hi", 0, 10), T(" >>", 10, 10), T(" Thanks", 20, 40) });
        Assert.Equal(2, w.Count);
        Assert.False(w[0].TurnBreak);
        Assert.True(w[1].TurnBreak);
        Assert.Equal("Thanks", w[1].Text);
    }

    [Fact]
    public void SkipsBracketedNonSpeechTags()
    {
        var w = MergeTokensToWords(new[] { T("[", 0, 5), T("Music", 5, 200), T("]", 200, 205), T(" From", 287, 314) });
        Assert.Single(w);
        Assert.Equal("From", w[0].Text);
    }

    [Fact]
    public void FirstWordIsNeverATurnBreak()
    {
        var w = MergeTokensToWords(new[] { T(" >>", 0, 0), T(" Hello", 10, 40) });
        Assert.Single(w);
        Assert.False(w[0].TurnBreak);
    }

    [Fact]
    public void EnforcesMonotonicNonDegenerateSpans()
    {
        var w = MergeTokensToWords(new[] { T(" A", 100, 120), T(" B", 110, 110) });
        Assert.Equal(2, w.Count);
        Assert.True(w[1].Start >= w[0].End);
        Assert.True(w[1].End >= w[1].Start);
    }
}
```

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test JamaDownloader.Tests --filter WordMergeTests`
Expected: FAIL — `RawToken`/`Word`/`WordMerge` do not exist.

- [ ] **Step 3: Create `JamaDownloader/Word.cs`**

```csharp
using System.Collections.Generic;
using System.Linq;

namespace JamaDownloader;

/// <summary>A raw Whisper token with centisecond timestamps.</summary>
public readonly record struct RawToken(string Text, long Start, long End);

/// <summary>A merged, timed word (seconds). TurnBreak marks a ">>" speaker switch.</summary>
public readonly record struct Word(double Start, double End, string Text, bool TurnBreak);

public static class WordMerge
{
    /// <summary>
    /// Merge Whisper sub-word tokens (centisecond timestamps) into timed words.
    /// ">>" markers flag the next word as a speaker-turn start; bracketed
    /// non-speech tags like [Music] are dropped (even split across tokens);
    /// trailing punctuation merges into the current word. Spans are made
    /// monotonic and non-degenerate.
    /// </summary>
    public static List<Word> MergeTokensToWords(IEnumerable<RawToken> tokens)
    {
        var words = new List<Word>();
        string curText = ""; double curStart = 0, curEnd = 0;
        bool have = false, curTurn = false, pendingTurn = false, inBracket = false;

        void Flush()
        {
            if (have && curText.Trim().Length > 0)
                words.Add(new Word(curStart, curEnd, curText.Trim(), curTurn));
            have = false; curText = ""; curTurn = false;
        }

        foreach (var tk in tokens)
        {
            var txt = tk.Text ?? "";
            var trimmed = txt.Trim();

            if (!inBracket && trimmed.Contains('[')) inBracket = true;
            if (inBracket) { if (trimmed.Contains(']')) inBracket = false; continue; }

            if (trimmed == ">>") { pendingTurn = true; continue; }
            if (string.IsNullOrWhiteSpace(txt)) continue;

            double s = tk.Start / 100.0, e = tk.End / 100.0;
            bool hasAlnum = trimmed.Any(char.IsLetterOrDigit);
            bool newWord = (txt.StartsWith(' ') && hasAlnum) || !have;
            if (newWord)
            {
                Flush();
                curStart = s; curEnd = e; curText = txt; have = true;
                if (pendingTurn) { curTurn = true; pendingTurn = false; }
            }
            else { curText += txt; curEnd = e; }
        }
        Flush();

        if (words.Count > 0) words[0] = words[0] with { TurnBreak = false };
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            double start = w.Start, end = w.End;
            if (i > 0 && start < words[i - 1].End) start = words[i - 1].End;
            if (end < start) end = start;
            words[i] = w with { Start = start, End = end };
        }
        return words;
    }
}
```

- [ ] **Step 4: Link `Word.cs` into the test project**

In `JamaDownloader.Tests/JamaDownloader.Tests.csproj`, add inside the linked-files `<ItemGroup>`:

```xml
    <Compile Include="..\JamaDownloader\Word.cs" Link="src\Word.cs" />
```

- [ ] **Step 5: Run to verify pass**

Run: `dotnet test JamaDownloader.Tests --filter WordMergeTests`
Expected: PASS (6 passing).

- [ ] **Step 6: Commit**

```bash
git add JamaDownloader/Word.cs JamaDownloader.Tests/
git commit -m "feat: pure token->word merge with turn markers and monotonic spans"
```

---

## Task 3: SpeakerLabeler (pure, TDD)

**Files:**
- Create: `JamaDownloader/SpeakerLabeler.cs`
- Modify: `JamaDownloader.Tests/JamaDownloader.Tests.csproj` (link it)
- Create: `JamaDownloader.Tests/SpeakerLabelerTests.cs`

- [ ] **Step 1: Write the failing tests**

`JamaDownloader.Tests/SpeakerLabelerTests.cs`:

```csharp
using JamaDownloader;

namespace JamaDownloader.Tests;

public class SpeakerLabelerTests
{
    // Build a word stream from text; "||" prefix on a token marks a turn break.
    private static List<Word> Words(string text)
    {
        var list = new List<Word>();
        double t = 0;
        foreach (var raw in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            bool turn = raw.StartsWith("||");
            var w = turn ? raw[2..] : raw;
            list.Add(new Word(t, t + 0.3, w, turn && list.Count > 0));
            t += 0.6;
        }
        if (list.Count > 0) list[0] = list[0] with { TurnBreak = false };
        return list;
    }

    [Fact]
    public void ExtractsHostAndGuestNamesInDialogue()
    {
        var w = Words("I'm Kate Schweitzer, Associate Editor. Staff writer John Doe joins. ||Thanks, Kate. ||According to findings.");
        var t = SpeakerLabeler.Label(w);
        Assert.Equal(SpeakerLabeler.Mode.Dialogue, t.Mode);
        Assert.Equal("Kate Schweitzer", t.Speakers[0].Name);
        Assert.Equal("KS", t.Speakers[0].Initials);
        Assert.Equal("John Doe", t.Speakers[1].Name);
    }

    [Fact]
    public void AlternatesSpeakersAcrossTurns()
    {
        var w = Words("I'm Kate Schweitzer. Staff writer John Doe. ||Thanks Kate. ||Back to you.");
        var t = SpeakerLabeler.Label(w);
        Assert.Equal(0, t.Turns[0].SpeakerIdx);
        Assert.Equal(1, t.Turns[1].SpeakerIdx);
        Assert.Equal(0, t.Turns[2].SpeakerIdx);
    }

    [Fact]
    public void FallsBackToGenericNamesWhenUnextractable()
    {
        var w = Words("Welcome to the show. We are joined by a guest today. ||Thanks, glad to be here. ||So tell us more.");
        var t = SpeakerLabeler.Label(w);
        Assert.Equal(SpeakerLabeler.Mode.Dialogue, t.Mode);
        Assert.Equal("Speaker 1", t.Speakers[0].Name);
        Assert.Equal("Speaker 2", t.Speakers[1].Name);
    }

    [Fact]
    public void MonologueWhenNoTurnsOrCues()
    {
        var w = Words("According to a new study in JAMA, the results were clear. Researchers found benefit.");
        var t = SpeakerLabeler.Label(w);
        Assert.Equal(SpeakerLabeler.Mode.Mono, t.Mode);
    }

    [Fact]
    public void MonologueSplitsParagraphsOnLongPause()
    {
        var list = new List<Word>
        {
            new(0.0, 0.3, "First.", false),
            new(0.4, 0.7, "Sentence.", false),
            new(3.0, 3.3, "After", false),   // 2.3s gap > 0.8 -> new paragraph
            new(3.4, 3.7, "pause.", false),
        };
        var t = SpeakerLabeler.Label(list);
        Assert.Equal(SpeakerLabeler.Mode.Mono, t.Mode);
        Assert.Equal(2, t.Turns.Count);
    }
}
```

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test JamaDownloader.Tests --filter SpeakerLabelerTests`
Expected: FAIL — `SpeakerLabeler` does not exist.

- [ ] **Step 3: Implement `JamaDownloader/SpeakerLabeler.cs`**

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace JamaDownloader;

/// <summary>
/// Turns a flat timed-word stream into speaker turns. Pure heuristics:
/// ">>"-derived TurnBreak flags split turns; intro patterns extract host/guest
/// names; with no turns/cues the episode is a single-narrator monologue split
/// into readable paragraphs by pauses.
/// </summary>
public static class SpeakerLabeler
{
    public enum Mode { Mono, Dialogue }
    public sealed record Speaker(string Name, string Initials, int ColorIdx);
    public sealed record Turn(int SpeakerIdx, IReadOnlyList<Word> Words);
    public sealed record Transcript(Mode Mode, IReadOnlyList<Speaker> Speakers, IReadOnlyList<Turn> Turns);

    private static readonly Regex HostRe = new(
        @"\b(?:I'm|I am)\s+(?:Dr\.?\s+)?([A-Z][a-z]+(?:\s+[A-Z][a-z]+)?)", RegexOptions.Compiled);
    private static readonly Regex GuestRe = new(
        @"\b(?:joined by|Staff writer|reporter|correspondent|here with)\s+(?:Dr\.?\s+)?([A-Z][a-z]+(?:\s+[A-Z][a-z]+)?)",
        RegexOptions.Compiled);
    private static readonly Regex DialogueCue = new(
        @"\b(?:joined by|Staff writer|reporter|correspondent|here with)\b|\bThanks,?\s+[A-Z][a-z]+",
        RegexOptions.Compiled);
    private static readonly Regex SentenceEnd = new(@"[.?!]""?$", RegexOptions.Compiled);

    public static Transcript Label(IReadOnlyList<Word> words)
    {
        if (words.Count == 0)
            return new Transcript(Mode.Mono, new[] { new Speaker("", "", 0) }, Array.Empty<Turn>());

        var rawTurns = SplitByTurnBreak(words);
        var fullText = string.Join(" ", words.Select(w => w.Text));
        bool dialogue = rawTurns.Count >= 2 && DialogueCue.IsMatch(fullText);

        if (!dialogue)
        {
            var paras = SplitMono(words).Select(p => new Turn(0, p)).ToList();
            return new Transcript(Mode.Mono, new[] { new Speaker("", "", 0) }, paras);
        }

        string host = Extract(HostRe, fullText) ?? "Speaker 1";
        string guest = Extract(GuestRe, fullText) ?? "Speaker 2";
        var speakers = new[]
        {
            new Speaker(host, Initials(host), 0),
            new Speaker(guest, Initials(guest), 1),
        };
        var turns = new List<Turn>();
        for (int i = 0; i < rawTurns.Count; i++)
            turns.Add(new Turn(i % 2, rawTurns[i]));
        return new Transcript(Mode.Dialogue, speakers, turns);
    }

    private static List<List<Word>> SplitByTurnBreak(IReadOnlyList<Word> words)
    {
        var turns = new List<List<Word>>();
        var cur = new List<Word>();
        foreach (var w in words)
        {
            if (w.TurnBreak && cur.Count > 0) { turns.Add(cur); cur = new List<Word>(); }
            cur.Add(w);
        }
        if (cur.Count > 0) turns.Add(cur);
        return turns;
    }

    private static List<List<Word>> SplitMono(IReadOnlyList<Word> words)
    {
        var paras = new List<List<Word>>();
        var cur = new List<Word>();
        int sentences = 0;
        for (int i = 0; i < words.Count; i++)
        {
            if (cur.Count > 0)
            {
                double gap = words[i].Start - words[i - 1].End;
                bool endsSentence = SentenceEnd.IsMatch(words[i - 1].Text);
                if (gap > 0.8 || (sentences >= 6 && endsSentence))
                {
                    paras.Add(cur); cur = new List<Word>(); sentences = 0;
                }
            }
            cur.Add(words[i]);
            if (SentenceEnd.IsMatch(words[i].Text)) sentences++;
        }
        if (cur.Count > 0) paras.Add(cur);
        return paras;
    }

    private static string? Extract(Regex re, string text)
    {
        var m = re.Match(text);
        return m.Success ? m.Groups[1].Value.Trim().TrimEnd(',', '.') : null;
    }

    private static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        if (parts.Length == 1) return parts[0][..1].ToUpperInvariant();
        return (parts[0][..1] + parts[^1][..1]).ToUpperInvariant();
    }
}
```

- [ ] **Step 4: Link `SpeakerLabeler.cs` into the test project**

Add to the linked-files `<ItemGroup>` in the test csproj:

```xml
    <Compile Include="..\JamaDownloader\SpeakerLabeler.cs" Link="src\SpeakerLabeler.cs" />
```

- [ ] **Step 5: Run to verify pass**

Run: `dotnet test JamaDownloader.Tests --filter SpeakerLabelerTests`
Expected: PASS (5 passing).

- [ ] **Step 6: Commit**

```bash
git add JamaDownloader/SpeakerLabeler.cs JamaDownloader.Tests/
git commit -m "feat: heuristic speaker labeling (mono/dialogue, names, paragraphs)"
```

---

## Task 4: Rewrite OutputBuilder HTML (pure, TDD)

**Files:**
- Modify: `JamaDownloader/OutputBuilder.cs`
- Modify: `JamaDownloader.Tests/JamaDownloader.Tests.csproj` (link it)
- Create: `JamaDownloader.Tests/OutputBuilderTests.cs`

- [ ] **Step 1: Write structural tests**

`JamaDownloader.Tests/OutputBuilderTests.cs`:

```csharp
using System.Text.RegularExpressions;
using JamaDownloader;

namespace JamaDownloader.Tests;

public class OutputBuilderTests
{
    private static Episode Ep() => new("My Episode", "https://edhub/x", "https://mp3", null, "3:36", "");

    [Fact]
    public void RendersOneSpanPerWordAndCueArray()
    {
        var words = new List<Word> { new(0, 0.3, "Hello", false), new(0.4, 0.7, "world.", false) };
        var t = SpeakerLabeler.Label(words);
        var html = OutputBuilder.BuildHtml(Ep(), "ep.mp3", t);
        Assert.Equal(2, Regex.Matches(html, "class=\"w\"").Count);
        Assert.Contains("\"s\":0", html);
        Assert.Contains("ep.mp3", html);
        Assert.Contains("My Episode", html);
    }

    [Fact]
    public void DialogueRendersSpeakerNameAndAvatar()
    {
        var w = new List<Word>
        {
            new(0,0.3,"I'm",false), new(0.4,0.7,"Kate",false), new(0.8,1.1,"Schweitzer.",false),
            new(1.2,1.5,"Staff",false), new(1.6,1.9,"writer",false), new(2.0,2.3,"John",false), new(2.4,2.7,"Doe.",false),
            new(3.0,3.3,"Thanks,",true), new(3.4,3.7,"Kate.",false),
        };
        var t = SpeakerLabeler.Label(w);
        var html = OutputBuilder.BuildHtml(Ep(), "ep.mp3", t);
        Assert.Contains("Kate Schweitzer", html);
        Assert.Contains("class=\"avatar", html);
    }
}
```

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test JamaDownloader.Tests --filter OutputBuilderTests`
Expected: FAIL — `OutputBuilder` not linked / old `BuildHtml` signature.

- [ ] **Step 3: Replace `JamaDownloader/OutputBuilder.cs`**

(Keep `Slugify`. CSS/JS derive from the validated spike page, plus avatars + per-speaker colors. Braces are kept literal via a placeholder template + `Replace` — never `$"..."`.)

```csharp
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

        string pub = ep.PubDate?.ToString("MMMM d, yyyy") ?? "";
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
```

- [ ] **Step 4: Link `OutputBuilder.cs` into the test project**

Add to the linked-files `<ItemGroup>`:

```xml
    <Compile Include="..\JamaDownloader\OutputBuilder.cs" Link="src\OutputBuilder.cs" />
```

- [ ] **Step 5: Run to verify pass**

Run: `dotnet test JamaDownloader.Tests --filter OutputBuilderTests`
Expected: PASS (2 passing).

- [ ] **Step 6: Run the full suite + commit**

Run: `dotnet test JamaDownloader.Tests`
Expected: PASS (all: smoke + 6 + 5 + 2).

```bash
git add JamaDownloader/OutputBuilder.cs JamaDownloader.Tests/
git commit -m "feat: redesigned HTML output with avatars and word-level sync"
```

---

## Task 5: Rewrite WhisperTranscriber for token timestamps + per-model download

**Files:**
- Modify: `JamaDownloader/WhisperTranscriber.cs`

(After this task the main project will not build until Task 6 rewires `MainForm`; the test project is unaffected because it links only the pure files. Commit happens at end of Task 6.)

- [ ] **Step 1: Replace transcription + model members**

Keep `DecodeMp3To16kMonoWav` unchanged. Remove old `Cue`, `Result`, `ModelFileName`, `ModelDownloadUrl`, `GetModelPath()`, `EnsureModelAsync(http,log,progress,ct)`, `TranscribeAsync(mp3,log,ct)`, `CuesToJson`. Add:

```csharp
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
```

Ensure `using`s present: `System`, `System.Collections.Generic`, `System.IO`, `System.Linq`, `System.Net.Http`, `System.Text`, `System.Threading`, `System.Threading.Tasks`, `NAudio.Wave`, `NAudio.Wave.SampleProviders`, `Whisper.net`.

- [ ] **Step 2: (No build expected to pass yet — proceed to Task 6.)**

---

## Task 6: Rewire MainForm + delete dead files + csproj

**Files:**
- Modify: `JamaDownloader/MainForm.cs`, `JamaDownloader/JamaDownloader.csproj`
- Delete: `JamaDownloader/TranscriptScraper.cs`, `Aligner.cs`, `TranscriptResult.cs`

- [ ] **Step 1: Remove WebView2 from csproj**

Delete this line from `JamaDownloader/JamaDownloader.csproj`:

```xml
    <PackageReference Include="Microsoft.Web.WebView2" Version="1.0.2792.45" />
```

- [ ] **Step 2: Delete dead files**

```bash
git rm JamaDownloader/TranscriptScraper.cs JamaDownloader/Aligner.cs JamaDownloader/TranscriptResult.cs
```

- [ ] **Step 3: Add the model selector field + control**

Add field near the other controls in `MainForm`:

```csharp
    private readonly ComboBox _modelBox = new();
```

In `BuildLayout`, append to the `actions` FlowLayoutPanel (after `_openWhenDoneCheck`):

```csharp
        var modelLbl = new Label { Text = "Model:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(18, 10, 4, 0) };
        _modelBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _modelBox.Items.AddRange(WhisperTranscriber.ModelChoices);
        _modelBox.SelectedItem = WhisperTranscriber.DefaultModel;
        _modelBox.AutoSize = true;
        _modelBox.Margin = new Padding(0, 6, 0, 0);
        actions.Controls.Add(modelLbl);
        actions.Controls.Add(_modelBox);
```

- [ ] **Step 4: Replace the per-episode pipeline**

In `DownloadSelectedAsync`, replace everything from the comment `// 2. Make sure the Whisper model ...` down to the end of the debug-dump `try { ... } catch { ... }` block (i.e. up to but not including `if (_openWhenDoneCheck.Checked)`) with:

```csharp
                string modelName = (_modelBox.SelectedItem as string) ?? WhisperTranscriber.DefaultModel;

                // 2. Ensure model present (downloads on demand)
                SetStatus($"Checking Whisper model ({modelName}) ...");
                var modelProgress = new Progress<double>(f => SetProgress(f));
                await WhisperTranscriber.EnsureModelAsync(_http, modelName, Log, modelProgress, _cts.Token);
                SetProgress(0);

                // 3. Whisper -> text + word-level timestamps
                SetStatus("Transcribing with Whisper ...");
                Log("Transcribing with Whisper ...");
                var wr = await WhisperTranscriber.TranscribeAsync(mp3Path, modelName, Log, _cts.Token);

                // 4. Speaker turns / names (heuristic)
                SetStatus("Labeling speakers ...");
                var transcript = SpeakerLabeler.Label(wr.Words);
                Log($"Mode: {transcript.Mode}, {transcript.Turns.Count} turns, {transcript.Speakers.Count} speaker(s).");

                // 5. Embed transcript into MP3 (ID3v2 USLT)
                SetStatus("Embedding transcript into MP3 ...");
                Mp3Tagger.EmbedMetadata(mp3Path, ep, wr.PlainText, Log);

                // 6. Build HTML
                SetStatus("Building HTML ...");
                var html = OutputBuilder.BuildHtml(ep, Path.GetFileName(mp3Path), transcript);
                await File.WriteAllTextAsync(htmlPath, html, _cts.Token);
                Log($"Saved HTML -> {Path.GetFileName(htmlPath)}");
```

- [ ] **Step 5: Disable the model box during a run**

Where `_refreshBtn.Enabled = false; _downloadBtn.Enabled = false;` are set at the start of `DownloadSelectedAsync`, add `_modelBox.Enabled = false;`. In the `finally`, add `try { _modelBox.Enabled = true; } catch { }`.

- [ ] **Step 6: Build**

Run: `dotnet build JamaDownloader/JamaDownloader.csproj`
Expected: PASS — no WebView2, no `Aligner`/`TranscriptScraper`/`Cue`/`CuesToJson` references.

- [ ] **Step 7: Full test suite**

Run: `dotnet test JamaDownloader.Tests`
Expected: PASS (all).

- [ ] **Step 8: Commit (covers Tasks 5 + 6)**

```bash
git add -A
git commit -m "feat: pure-Whisper pipeline, model selector; drop EdHub/WebView2/aligner"
```

---

## Task 7: WinForms UI polish (in-place)

**Files:**
- Modify: `JamaDownloader/MainForm.cs`

- [ ] **Step 1: Accent the primary button**

After `_downloadBtn` is configured in `BuildLayout`, add:

```csharp
        _downloadBtn.FlatStyle = FlatStyle.Flat;
        _downloadBtn.FlatAppearance.BorderSize = 0;
        _downloadBtn.BackColor = System.Drawing.Color.FromArgb(154, 27, 47);
        _downloadBtn.ForeColor = System.Drawing.Color.White;
```

- [ ] **Step 2: Add a title filter box + field**

Add field: `private readonly TextBox _filterBox = new();`

In `BuildLayout`, create a thin top panel and add it immediately after `Controls.Add(listPanel);`:

```csharp
        var filterPanel = new Panel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(14, 2, 14, 2) };
        _filterBox.Dock = DockStyle.Fill;
        _filterBox.PlaceholderText = "Filter episodes by title…";
        _filterBox.TextChanged += (_, _) => ApplyFilter();
        filterPanel.Controls.Add(_filterBox);
        Controls.Add(filterPanel);
```

- [ ] **Step 3: Add `ApplyFilter` and route population through it**

Add method:

```csharp
    private void ApplyFilter()
    {
        var q = _filterBox.Text.Trim();
        _list.BeginUpdate();
        _list.Items.Clear();
        for (int i = 0; i < _episodes.Count; i++)
        {
            var ep = _episodes[i];
            if (q.Length > 0 && ep.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
            var item = new ListViewItem(new[]
            {
                ep.Title,
                ep.PubDate?.ToString("yyyy-MM-dd") ?? "",
                ep.Duration,
                ep.Mp3Url.Split('?')[0].Split('/').Last()
            }) { Tag = i };
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        _downloadBtn.Enabled = _list.SelectedItems.Count > 0;
    }
```

In `LoadEpisodesAsync`, replace the `foreach (var ep in _episodes) { ... _list.Items.Add(item); }` block with a single `ApplyFilter();` call (keep the `SetStatus`/`Log` lines and the `if (_list.Items.Count > 0) _list.Items[0].Selected = true;`).

- [ ] **Step 4: Map selection through the `Tag` index**

In `DownloadSelectedAsync`, replace the `selectedIndices`/`picks` lines with:

```csharp
        var picks = _list.SelectedItems.Cast<ListViewItem>()
            .Select(it => _episodes[(int)it.Tag!]).ToList();
```

(Remove the now-unused `selectedIndices` local.)

- [ ] **Step 5: Build + manual smoke**

Run: `dotnet build JamaDownloader/JamaDownloader.csproj`
Expected: PASS. Launch `dotnet run --project JamaDownloader`; confirm list loads, filter narrows it, `small.en` is the default model.

- [ ] **Step 6: Commit**

```bash
git add JamaDownloader/MainForm.cs
git commit -m "feat: WinForms polish — accent button, title filter, Tag-mapped selection"
```

---

## Task 8: Update setup.bat and README

**Files:**
- Modify: `setup.bat`, `README.md`

- [ ] **Step 1: Pre-download small.en**

In `setup.bat`, change the model filename and URL from `ggml-base.en.bin` to `ggml-small.en.bin`
(`https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin`). Keep retry logic.

- [ ] **Step 2: Rewrite README transcript section**

In `README.md`: remove EdHub/Cloudflare/WebView2 mentions. Update "How the transcript is made" to: pure local Whisper with token-level timestamps → word-level karaoke sync; heuristic speaker turns/names (`>>` + intro patterns) with initial-based avatars; default model `small.en`, selectable in-app (tiny/base/small/medium). Remove `.debug.txt` from the file list.

- [ ] **Step 3: Commit**

```bash
git add setup.bat README.md
git commit -m "docs: small.en default, pure-Whisper pipeline, drop EdHub/Cloudflare"
```

---

## Task 9: End-to-end verification on a real episode

**Files:** none (manual)

- [ ] **Step 1: Process one short episode**

Launch `dotnet run --project JamaDownloader`. Pick a ~4 min episode, model `small.en`, **Download selected**. HTML auto-opens.

- [ ] **Step 2: Verify acceptance criteria (spec §7)**

- Word highlight tracks audio with no cumulative drift (check start AND near end).
- Dialogue episode: two speakers, avatars + names + distinct colors; monologue: clean paragraphs, no avatars.
- No browser/Cloudflare window ever appears.
- Progress bar fills; dark mode works (toggle OS theme).

- [ ] **Step 3: Tune if needed**

Heuristic tweaks (name regex, 0.8s gap, dialogue cue) go back into `SpeakerLabeler`/`WordMerge` with a new test. Commit any fix.

---

## Self-Review Notes

- **Spec coverage:** §5.1 WhisperTranscriber → Tasks 2,5. §5.2 SpeakerLabeler → Task 3. §5.3 OutputBuilder → Task 4. §5.4 Mp3Tagger → unchanged (Task 6 passes `PlainText`). §5.5 MainForm/UI/model picker/debug-dump removal → Tasks 6,7. §5.6 csproj/setup/README → Tasks 6,8. §6 deletions → Task 6. §7 acceptance → Task 9.
- **Type consistency:** `RawToken(Text,Start,End)`, `Word(Start,End,Text,TurnBreak)`, `WordMerge.MergeTokensToWords`, `WhisperTranscriber.Result(PlainText,Words)`, `SpeakerLabeler.{Mode,Speaker(Name,Initials,ColorIdx),Turn(SpeakerIdx,Words),Transcript(Mode,Speakers,Turns)}`, `OutputBuilder.BuildHtml(Episode,string,SpeakerLabeler.Transcript)` — identical across all tasks and tests.
- **Green-build invariant:** Tasks 1–4 are additive and keep the main project building; the test project links only pure files so it is immune to the Task 5→6 integration window. Tasks 5+6 land together (Task 6 Step 8). Tests pass at every commit.
- **Decoupling check:** pure files (`Word.cs`, `SpeakerLabeler.cs`, `OutputBuilder.cs`, `Episode.cs`) reference no WinForms/Whisper/NAudio types, so linking them into a `net8.0` test project compiles cleanly.
