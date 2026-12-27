namespace App.UI.Tests;

public class RelativeTimeTests
{
    [Theory]
    [InlineData(0.2, "gerade eben", "eine Minute")]
    [InlineData(5, "vor 5 Minuten", "5 Minuten")]
    [InlineData(61, "vor einer Stunde", "eine Stunde")]
    [InlineData(60 * 24 * 3, "vor 3 Tagen", "3 Tage")]
    [InlineData(60 * 24 * 70, "vor 2 Monaten", "2 Monate")]
    [InlineData(60 * 24 * 365.25 * 17.5, "vor 17 Jahren", "17 Jahre")]
    public void Texts(double minutes, string ago, string span)
    {
        var time = TimeSpan.FromMinutes(minutes);
        Assert.Equal((ago, span), (RelativeTime.Ago(time), RelativeTime.Span(time)));
    }
}
