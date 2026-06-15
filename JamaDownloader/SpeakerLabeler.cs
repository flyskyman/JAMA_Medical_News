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
