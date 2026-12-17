using PrismWave_WinUI.Infrastructure.Audio;
using Xunit;

namespace PrismWave.WinUI.Tests;

public sealed class EqualizerTests
{
    [Fact]
    public void SharedCurveSurvivesRestartAndCanBeBypassedAndRemoved()
    {
        var path = Path.Combine(Path.GetTempPath(), $"prism-eq-{Guid.NewGuid():N}.json");
        try
        {
            var source = new EqualizerPreset("我的耳机", [2, 0, 1, 0, 0, -6, 0, 1, 0, 0]);
            var imported = Assert.IsType<EqualizerPreset>(EqualizerPreset.Parse(source.Share()));
            var eq = new Equalizer(path);
            eq.Save(imported);
            eq.Apply(true, imported.Gains);
            var loaded = new Equalizer(path);
            Assert.Equal(source.Name, Assert.Single(loaded.Saved).Name);
            Assert.True(loaded.Gains.SequenceEqual(source.Gains));
            Assert.Contains("f=1000:t=o:w=1:g=-6", loaded.Filter);
            Assert.Throws<ArgumentException>(() => loaded.Save(imported));
            var changes = new List<string>();
            loaded.FilterChanged += changes.Add;
            loaded.Apply(false, loaded.Gains);
            loaded.Delete(loaded.Saved.Single());
            Assert.Equal("", Assert.Single(changes));
            var final = new Equalizer(path);
            Assert.False(final.Enabled);
            Assert.Empty(final.Saved);
            Assert.True(final.Gains.SequenceEqual(source.Gains));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("PW-EQ1:{")]
    [InlineData("PW-EQ1:{\"Name\":\"bad\",\"Gains\":[1]}")]
    [InlineData("PW-EQ1:{\"Name\":\"bad\",\"Gains\":[0,0,0,0,0,0,0,0,0,13]}")]
    [InlineData("PW-EQ2:{}")]
    public void RejectsInvalidShareCodes(string code) => Assert.Null(EqualizerPreset.Parse(code));
}
