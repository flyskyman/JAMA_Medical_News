using Xunit;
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
        // Realistic dialogue: a "joined by" cue marks it as dialogue, but the
        // names are unextractable (no "I'm <Name>", and "joined by a guest" has
        // no capitalized name), so both speakers fall back to generic labels.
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
