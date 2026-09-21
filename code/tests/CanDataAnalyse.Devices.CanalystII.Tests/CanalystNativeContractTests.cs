using System.Runtime.InteropServices;
using CanDataAnalyse.Devices.CanalystII;

namespace CanDataAnalyse.Devices.CanalystII.Tests;

public sealed class CanalystNativeContractTests
{
    [Test]
    public void BundledX64SdkExportsRequiredContract()
    {
        using var native = CanalystNativeLibrary.Load(
            CanalystNativeLibraryLocator.GetBundledPath());

        Assert.That(native, Is.Not.Null);
    }

    [Test]
    public void NativeStructuresMatchOfficialX64SdkLayout()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Marshal.SizeOf<CanalystBoardInfoNative>(), Is.EqualTo(80));
            Assert.That(Marshal.SizeOf<CanalystCanObjectNative>(), Is.EqualTo(24));
            Assert.That(Marshal.SizeOf<CanalystInitConfigNative>(), Is.EqualTo(16));
            Assert.That(Marshal.OffsetOf<CanalystCanObjectNative>(
                nameof(CanalystCanObjectNative.Data)).ToInt32(), Is.EqualTo(13));
            Assert.That(Marshal.OffsetOf<CanalystInitConfigNative>(
                nameof(CanalystInitConfigNative.Mode)).ToInt32(), Is.EqualTo(15));
        });
    }

    [TestCase(20_000, 0x18, 0x1C)]
    [TestCase(125_000, 0x03, 0x1C)]
    [TestCase(500_000, 0x00, 0x1C)]
    [TestCase(1_000_000, 0x00, 0x14)]
    public void MapsDocumentedBitrates(int bitrate, byte timing0, byte timing1)
    {
        var timing = CanalystIIBitrateTable.Get(bitrate);

        Assert.That(timing, Is.EqualTo(new CanalystBitTiming(timing0, timing1)));
    }

    [Test]
    public void RejectsUndocumentedBitrate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanalystIIBitrateTable.Get(123_456));
    }
}
