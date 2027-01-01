namespace App.Core.Tests;

public class KeyPhraseTests
{
    [Fact]
    public void Lists_AreCleanAndLongEnough()
    {
        foreach (var words in new[] { KeyPhrase.Adjectives, KeyPhrase.Nouns })
        {
            Assert.Equal(words.Distinct(), words);
            Assert.All(words, w => Assert.Matches("^[a-z]{3,}$", w));
        }
        // Mit weniger wäre ein Schlüssel trotz der Obergrenze beim Anbieter zu leicht zu erraten.
        Assert.True(Math.Log2(Math.Pow(KeyPhrase.Adjectives.Length, 2) * KeyPhrase.Nouns.Length * 10_000) > 38);
        // ohw.tf verlangt mindestens 16 Zeichen.
        Assert.True(KeyPhrase.Adjectives.Min(w => w.Length) * 2 + KeyPhrase.Nouns.Min(w => w.Length) + 7 >= 16);
    }

    [Fact]
    public void Create_IsReadableAndDifferentEachTime()
    {
        var keys = Enumerable.Range(0, 200).Select(_ => KeyPhrase.Create()).ToList();
        Assert.All(keys, k => Assert.Matches("^[a-z]+er-[a-z]+er-[a-z]+-[0-9]{4}$", k));
        Assert.Equal(200, keys.Distinct().Count());
    }

    [Theory]
    [InlineData("  Flinker blauer Dachs 4821 ", "flinker-blauer-dachs-4821")]
    [InlineData("flinker-blauer-dachs-4821", "flinker-blauer-dachs-4821")]
    [InlineData("aB3_xYz-anderer-Key", "aB3_xYz-anderer-Key")]
    [InlineData(" ", "")]
    public void Tidy_ForgivesTyping(string typed, string expected) => Assert.Equal(expected, KeyPhrase.Tidy(typed));
}
