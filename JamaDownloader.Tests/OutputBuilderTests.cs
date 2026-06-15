using Xunit;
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
