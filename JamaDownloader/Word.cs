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
