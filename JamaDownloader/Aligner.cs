using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace JamaDownloader;

/// <summary>
/// Aligns EdHub authoritative-text sentences to Whisper-derived timestamps.
///
/// Idea: both transcripts describe the same audio with highly similar word
/// sequences, just slightly different phrasing. We tokenize both into a flat
/// word stream, greedily walk through them in lockstep matching identical
/// words, then for each EdHub sentence we take min(start) / max(end) of the
/// Whisper-time slots that matched any word in that sentence.
/// </summary>
public static class Aligner
{
    public sealed record AlignedSentence(string Speaker, string Text, double Start, double End);

    private static readonly Regex SpeakerLine = new(
        @"^\s*([A-Z][a-zA-Z]+)\s*:\s*(.*?)\s*$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex SentSplit = new(
        @"(?<=[\.\?\!])\s+(?=[A-Z\""'\(])",
        RegexOptions.Compiled);

    private static readonly Regex WordRe = new(
        @"[A-Za-z][A-Za-z'\-]*",
        RegexOptions.Compiled);

    /// <summary>
    /// Parse an EdHub-style transcript string into (Speaker, Sentence) pairs.
    /// Paragraphs are separated by blank lines, each paragraph starts with
    /// "Speaker:".
    /// </summary>
    public static List<(string Speaker, string Text)> ParseEdHubText(string text)
    {
        var result = new List<(string Speaker, string Text)>();
        var paragraphs = Regex.Split(text.Trim(), @"\n\s*\n");
        string lastSpeaker = "";
        // Drop accidental layout-duplicated paragraphs
        var seenParagraphs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in paragraphs)
        {
            var p = raw.Trim();
            if (p.Length == 0) continue;
            var dedupeKey = Regex.Replace(p, @"\s+", " ").Trim();
            if (dedupeKey.Length > 20 && !seenParagraphs.Add(dedupeKey))
                continue;
            string speaker = lastSpeaker;
            string body = p;
            var m = SpeakerLine.Match(p);
            if (m.Success)
            {
                speaker = m.Groups[1].Value;
                body = m.Groups[2].Value.Trim();
                lastSpeaker = speaker;
            }
            // split body into sentences
            var sentences = SentSplit.Split(body).Select(s => s.Trim())
                                                  .Where(s => s.Length > 0).ToArray();
            foreach (var s in sentences)
                result.Add((speaker, s));
        }
        return result;
    }

    /// <summary>
    /// Given Whisper segments (with timestamps), expand each to per-word
    /// approximate timestamps (linear character interpolation within a segment).
    /// </summary>
    public sealed record TimedWord(double Start, double End, string Word);

    public static List<TimedWord> ExpandToWords(IReadOnlyList<WhisperTranscriber.Cue> cues)
    {
        var words = new List<TimedWord>();
        foreach (var cue in cues)
        {
            var text = cue.Text;
            if (string.IsNullOrWhiteSpace(text)) continue;
            var matches = WordRe.Matches(text);
            if (matches.Count == 0) continue;
            double dur = Math.Max(0.001, cue.End - cue.Start);
            int totalChars = Math.Max(1, text.Length);
            foreach (Match m in matches)
            {
                double sFrac = (double)m.Index / totalChars;
                double eFrac = (double)(m.Index + m.Length) / totalChars;
                words.Add(new TimedWord(
                    cue.Start + sFrac * dur,
                    cue.Start + eFrac * dur,
                    m.Value.ToLowerInvariant()));
            }
        }
        return words;
    }

    /// <summary>
    /// Greedy left-to-right alignment. For each EdHub word, scan forward in
    /// the Whisper stream within a window for an exact match. If not found,
    /// the word stays unmatched (and the sentence relies on its other words
    /// for timing).
    /// </summary>
    private static int[] GreedyAlign(List<string> edhubWords, List<TimedWord> whisperWords)
    {
        var result = new int[edhubWords.Count];
        for (int i = 0; i < result.Length; i++) result[i] = -1;

        int wPos = 0;
        for (int i = 0; i < edhubWords.Count; i++)
        {
            var target = edhubWords[i];
            // Search forward window of up to 40 Whisper words
            int window = Math.Min(whisperWords.Count, wPos + 40);
            int found = -1;
            for (int j = wPos; j < window; j++)
            {
                if (whisperWords[j].Word == target) { found = j; break; }
            }
            if (found >= 0)
            {
                result[i] = found;
                wPos = found + 1;
            }
            // (else: leave -1, don't advance wPos so a later word can match)
        }
        return result;
    }

    public static List<AlignedSentence> Align(
        List<(string Speaker, string Text)> edhubSentences,
        IReadOnlyList<WhisperTranscriber.Cue> whisperCues)
    {
        var whisperWords = ExpandToWords(whisperCues);
        double totalWhisperEnd = whisperWords.Count > 0 ? whisperWords[^1].End : 0;

        // Flatten EdHub words
        var flat = new List<(int SentIdx, string Word)>();
        for (int s = 0; s < edhubSentences.Count; s++)
        {
            foreach (Match m in WordRe.Matches(edhubSentences[s].Text))
                flat.Add((s, m.Value.ToLowerInvariant()));
        }

        int n = flat.Count;
        if (n == 0)
            return new List<AlignedSentence>();

        var edhubWordList = flat.Select(f => f.Word).ToList();
        var matches = GreedyAlign(edhubWordList, whisperWords);

        // Build per-word time estimates. Anchored words get the Whisper time
        // directly; unanchored words are LINEARLY INTERPOLATED between the
        // nearest anchors on either side, so every word ends up with a
        // monotonic, plausible timestamp.
        var wordStart = new double[n];
        var wordEnd = new double[n];

        // Find prev/next anchor index for each EdHub word
        var prevAnchor = new int[n];
        int pa = -1;
        for (int i = 0; i < n; i++)
        {
            if (matches[i] >= 0) pa = i;
            prevAnchor[i] = pa;
        }
        var nextAnchor = new int[n];
        int na = -1;
        for (int i = n - 1; i >= 0; i--)
        {
            if (matches[i] >= 0) na = i;
            nextAnchor[i] = na;
        }

        double TimeOfAnchor(int idx, bool start) {
            var w = whisperWords[matches[idx]];
            return start ? w.Start : w.End;
        }

        for (int i = 0; i < n; i++)
        {
            if (matches[i] >= 0)
            {
                var w = whisperWords[matches[i]];
                wordStart[i] = w.Start;
                wordEnd[i] = w.End;
                continue;
            }
            int p = prevAnchor[i];
            int q = nextAnchor[i];
            if (p < 0 && q < 0)
            {
                // No anchors at all -- fall back to proportional position
                double frac = (double)i / Math.Max(1, n);
                wordStart[i] = wordEnd[i] = frac * totalWhisperEnd;
            }
            else if (p < 0)
            {
                // Before the first anchor -- back off proportionally to it
                double tQ = TimeOfAnchor(q, true);
                double frac = q == 0 ? 0 : (double)i / q;
                double t = frac * tQ;
                wordStart[i] = wordEnd[i] = t;
            }
            else if (q < 0)
            {
                // After the last anchor -- extrapolate from it
                double tP = TimeOfAnchor(p, false);
                double remaining = Math.Max(0, totalWhisperEnd - tP);
                int rest = Math.Max(1, n - 1 - p);
                double frac = (double)(i - p) / rest;
                wordStart[i] = wordEnd[i] = tP + frac * remaining;
            }
            else
            {
                // Linear interpolation between previous and next anchor
                double tP = TimeOfAnchor(p, false);
                double tQ = TimeOfAnchor(q, true);
                double frac = (double)(i - p) / (q - p);
                wordStart[i] = wordEnd[i] = tP + frac * (tQ - tP);
            }
        }

        // Per-sentence: first word's start, last word's end
        var result = new List<AlignedSentence>();
        int wordIdx = 0;
        for (int s = 0; s < edhubSentences.Count; s++)
        {
            int firstWordIdx = wordIdx;
            int lastWordIdx = wordIdx;
            while (lastWordIdx < n && flat[lastWordIdx].SentIdx == s) lastWordIdx++;
            lastWordIdx--; // inclusive

            double start, end;
            if (firstWordIdx > lastWordIdx)
            {
                // Sentence had no words (shouldn't happen)
                start = result.Count > 0 ? result[^1].End : 0;
                end = start + 0.5;
            }
            else
            {
                start = wordStart[firstWordIdx];
                end = wordEnd[lastWordIdx];
                if (end < start + 0.3) end = start + 0.3;
            }
            result.Add(new AlignedSentence(edhubSentences[s].Speaker, edhubSentences[s].Text, start, end));
            wordIdx = lastWordIdx + 1;
        }

        // Patch monotonicity violations (defensive)
        for (int s = 1; s < result.Count; s++)
        {
            if (result[s].Start < result[s - 1].End)
            {
                var newStart = result[s - 1].End;
                var newEnd = Math.Max(result[s].End, newStart + 0.3);
                result[s] = result[s] with { Start = newStart, End = newEnd };
            }
        }
        return result;
    }
}
