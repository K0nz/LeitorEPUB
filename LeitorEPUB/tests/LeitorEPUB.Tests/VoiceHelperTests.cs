using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class VoiceHelperTests
{
    [Fact]
    public void GetLabel_PrefersDescription()
    {
        Assert.Equal("Microsoft Maria", VoiceHelper.GetLabel("Microsoft Maria", "TTS_MS_PT_MARIA"));
    }

    [Fact]
    public void GetLabel_FallsBackToNameWhenDescriptionIsBlank()
    {
        Assert.Equal("Bdl", VoiceHelper.GetLabel("", "Bdl"));
        Assert.Equal("Clb", VoiceHelper.GetLabel("   ", "Clb"));
        Assert.Equal("Slt", VoiceHelper.GetLabel(null, "Slt"));
    }

    [Fact]
    public void GetLabel_ReturnsUnknownWhenBothAreBlank()
    {
        Assert.Equal("Desconhecida", VoiceHelper.GetLabel("", ""));
    }
}
