using PreviewCore;

namespace PreviewCore.Tests;

/// <summary>
/// Tools › Assign Profile (ImageFrame.assign(colorSpace:) and CGColorSpace.assignableProfiles in the macOS port): the pixel
/// values are reinterpreted in the chosen colour space. The Windows buffer is sRGB, so the reinterpreted colours are
/// converted into sRGB (relative colorimetric, clipped).
/// </summary>
public class AssignProfileTests
{
    private static RGBABuffer Fill(byte r, byte g, byte b, byte a = 255)
    {
        var img = new RGBABuffer(2, 2);
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            img.Pixels[i] = r;
            img.Pixels[i + 1] = g;
            img.Pixels[i + 2] = b;
            img.Pixels[i + 3] = a;
        }
        return img;
    }

    private static ColorProfile Profile(string name) => ColorProfiles.Assignable.Single(p => p.Name == name);

    private static void Near(int expected, byte actual) => Assert.InRange(actual, expected - 1, expected + 1);

    [Fact]
    public void ListMatchesTheMacPort()
    {
        Assert.Equal(["sRGB IEC61966-2.1", "Display P3", "Adobe RGB (1998)", "Generic RGB", "ROMM RGB", "Rec. ITU-R BT.709",
            "Rec. ITU-R BT.2020", "Generic Gray Gamma 2.2"], ColorProfiles.Assignable.Select(p => p.Name));
    }

    [Fact]
    public void SrgbLeavesThePixelsAlone()
    {
        var img = Fill(10, 128, 250, 77);
        var back = ColorProfiles.Reinterpret(img, Profile("sRGB IEC61966-2.1"))!;
        Assert.Equal(img.Pixels, back.Pixels);
    }

    [Fact]
    public void DisplayP3RedIsClippedIntoSrgb()
    {
        // P3 (128, 0, 0): linear 0.2158 × the P3→sRGB matrix (1.2249, -0.0420, -0.0196) → sRGB (141, 0, 0).
        var back = ColorProfiles.Reinterpret(Fill(128, 0, 0, 200), Profile("Display P3"))!;
        Near(141, back.Pixels[0]);
        Assert.Equal(0, back.Pixels[1]);
        Assert.Equal(0, back.Pixels[2]);
        Assert.Equal(200, back.Pixels[3]);   // alpha is kept
        var white = ColorProfiles.Reinterpret(Fill(255, 255, 255), Profile("Display P3"))!;
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, white.Pixels[..4]);
    }

    [Fact]
    public void GreysStayGreyAndFollowTheTransferFunction()
    {
        // Adobe RGB gamma 563/256: 128 → linear 0.2197 → sRGB 129. ROMM gamma 1.8 (D50 white → D65 white): 128 → 146.
        // BT.709 inverse camera curve: 128 → linear 0.2615 → 140. Generic RGB (linear, as the macOS port): 128 → 188.
        foreach (var (name, expected) in new[] { ("Adobe RGB (1998)", 129), ("ROMM RGB", 146), ("Rec. ITU-R BT.709", 140), ("Generic RGB", 188) })
        {
            var back = ColorProfiles.Reinterpret(Fill(128, 128, 128), Profile(name))!;
            Near(expected, back.Pixels[0]);
            Near(back.Pixels[0], back.Pixels[1]);
            Near(back.Pixels[0], back.Pixels[2]);
            var black = ColorProfiles.Reinterpret(Fill(0, 0, 0), Profile(name))!;
            Assert.Equal(new byte[] { 0, 0, 0 }, black.Pixels[..3]);
            var white = ColorProfiles.Reinterpret(Fill(255, 255, 255), Profile(name))!;
            Assert.All(white.Pixels[..3], v => Assert.InRange(v, 254, 255));
        }
    }

    [Fact]
    public void GrayProfileOnlyAppliesToGreyImages()
    {
        // Core Graphics cannot tag an RGB image with a grey colour space (the macOS port then beeps).
        Assert.Null(ColorProfiles.Reinterpret(Fill(128, 0, 0), Profile("Generic Gray Gamma 2.2")));
        var grey = ColorProfiles.Reinterpret(Fill(128, 128, 128), Profile("Generic Gray Gamma 2.2"))!;
        Near(129, grey.Pixels[0]);
        Assert.Equal(grey.Pixels[0], grey.Pixels[1]);
        Assert.Equal(grey.Pixels[0], grey.Pixels[2]);
    }

    [Fact]
    public void FrameAssignReplacesTheBaseAndNamesTheProfile()
    {
        var f = new ImageFrame(Fill(128, 0, 0), new ImageProperties { [ImageProperties.ProfileName] = "sRGB IEC61966-2.1" });
        Assert.True(f.Assign(Profile("Display P3")));
        Near(141, f.Base.Pixels[0]);
        Assert.Equal("Display P3", f.Properties[ImageProperties.ProfileName]);
        Assert.False(f.Assign(Profile("Generic Gray Gamma 2.2")));
        Assert.Equal("Display P3", f.Properties[ImageProperties.ProfileName]);
    }
}
