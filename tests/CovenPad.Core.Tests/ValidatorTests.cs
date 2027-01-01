using CovenPad.Core.Models;
using CovenPad.Core.Validation;

namespace CovenPad.Core.Tests;

public class ValidatorTests
{
    [Fact]
    public void FileName_NormalizesInvalidChars()
    {
        var name = FileNameValidator.Normalize("bad<>name.txt");
        Assert.DoesNotContain('<', name);
        Assert.DoesNotContain('>', name);
        Assert.EndsWith(".txt", name);
    }

    [Fact]
    public void FileName_EmptyBecomesUnnamed()
    {
        Assert.Equal("unnamed.bin", FileNameValidator.Normalize(""));
        Assert.Equal("unnamed.bin", FileNameValidator.Normalize(null));
    }

    [Fact]
    public void FileName_PreservesCyrillicAndUnicode()
    {
        var name = FileNameValidator.Normalize("Фото 😀.jpg");
        Assert.Contains("Фото", name);
        Assert.EndsWith(".jpg", name);
    }

    [Theory]
    [InlineData(".", "unnamed.bin")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("dir\\lpt1 .jpg.", "_lpt1 .jpg")]
    [InlineData("aux", "_aux")]
    [InlineData("../folder/test.jpg.   ", "test.jpg")]
    public void NormalizedFileNames_AreUsableOnWindows(string original, string expected)
    {
        var name = FileNameValidator.Normalize(original);
        Assert.Equal(expected, name);
        Assert.True(FileNameValidator.IsValid(name));
    }

    [Fact]
    public void FileName_LimitsExtensionAndDoesNotSplitEmoji()
    {
        Assert.Equal(200, FileNameValidator.Normalize("a." + new string('b', 280)).Length);
        var name = FileNameValidator.Normalize(new string('a', 195) + "📸.jpg");
        Assert.Equal(new string('a', 195) + ".jpg", name);
    }

    [Fact]
    public void TextValidator_RejectsEmpty()
    {
        var (ok, err) = TextValidator.Validate("   ");
        Assert.False(ok);
        Assert.NotNull(err);
    }

    [Fact]
    public void TextValidator_AcceptsCyrillicAndEmoji()
    {
        var (ok, _) = TextValidator.Validate("Привет 👋\nвторая строка");
        Assert.True(ok);
    }

    [Fact]
    public void TextValidator_RejectsTooLong()
    {
        var (ok, _) = TextValidator.Validate(new string('a', TextValidator.MaxMessageChars + 1));
        Assert.False(ok);
    }

    [Fact]
    public void TransferValidator_ChunkCount()
    {
        Assert.Equal(0, TransferValidator.ChunkCount(0, 4096));
        Assert.Equal(1, TransferValidator.ChunkCount(100, 4096));
        Assert.Equal(1, TransferValidator.ChunkCount(4096, 4096));
        Assert.Equal(2, TransferValidator.ChunkCount(4097, 4096));
        Assert.Equal(3, TransferValidator.ChunkCount(10 * 1024 * 1024, 4 * 1024 * 1024));
    }

    [Fact]
    public void TransferValidator_RejectsNegativeSize()
    {
        var (ok, _) = TransferValidator.ValidateNewFile("a.bin", -1, 4096);
        Assert.False(ok);
    }

    [Fact]
    public void SettingsValidator_PortRange()
    {
        Assert.True(SettingsValidator.ValidatePort(47892).Ok);
        Assert.False(SettingsValidator.ValidatePort(80).Ok);
        Assert.False(SettingsValidator.ValidatePort(70000).Ok);
    }
}

public class DevicePermissionsTests
{
    [Fact]
    public void Permissions_RoundTripJson()
    {
        var p = new DevicePermissions();
        p.Grant(DevicePermission.MediaRead);
        p.Grant(DevicePermission.FileSend);
        var json = p.ToJson();
        var restored = DevicePermissions.FromJson(json);
        Assert.True(restored.Has(DevicePermission.MediaRead));
        Assert.True(restored.Has(DevicePermission.FileSend));
        Assert.False(restored.Has(DevicePermission.AudioControl));
    }

    [Fact]
    public void Permissions_FromNullJson_IsEmpty()
    {
        var p = DevicePermissions.FromJson(null);
        Assert.Empty(p.Granted);
    }

    [Fact]
    public void Permissions_FromCorruptedJson_IsEmpty()
    {
        var p = DevicePermissions.FromJson("{not json");
        Assert.Empty(p.Granted);
    }
}
