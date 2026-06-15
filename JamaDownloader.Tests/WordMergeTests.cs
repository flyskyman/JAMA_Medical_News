using Xunit;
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
