using System.Runtime.InteropServices;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.ChuangXinUsbCanFd;

namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd.Tests;

public sealed class ChuangXinUsbCanFdNativeContractTests
{
    [Test]
    public void Native_layout_matches_controlcanfd_1_23_headers()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Marshal.SizeOf<ChuangXinUsbCanFdDeviceInfoNative>(), Is.EqualTo(80));
            Assert.That(Marshal.SizeOf<ChuangXinUsbCanFdChannelInitConfigNative>(), Is.EqualTo(32));
            Assert.That(Marshal.SizeOf<ChuangXinUsbCanFdFrameNative>(), Is.EqualTo(16));
            Assert.That(Marshal.SizeOf<ChuangXinUsbCanFdTransmitDataNative>(), Is.EqualTo(20));
            Assert.That(Marshal.SizeOf<ChuangXinUsbCanFdReceiveDataNative>(), Is.EqualTo(24));
            Assert.That(ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U.DeviceType, Is.EqualTo(41));
            Assert.That(ChuangXinUsbCanFdDeviceProfile.Supported, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void Bundled_x64_library_is_loadable_and_has_required_exports()
    {
        var path = ChuangXinUsbCanFdNativeLibraryLocator.GetBundledPath();

        Assert.That(File.Exists(path), Is.True, path);
        AssertLoadSucceedsOrReportsMissingVendorRuntime(path);
    }

    [Test]
    public void Bundled_sdk_enumeration_is_safe_without_assuming_hardware_presence()
    {
        var path = ChuangXinUsbCanFdNativeLibraryLocator.GetBundledPath();
        var previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = Path.GetDirectoryName(path)!;
        try
        {
            ChuangXinUsbCanFdNativeLibrary? library;
            try
            {
                library = ChuangXinUsbCanFdNativeLibrary.Load(path);
            }
            catch (CanDeviceOperationException exception)
            {
                Assert.That(exception.Error.Code, Is.EqualTo(CanDeviceErrorCode.DriverUnavailable));
                return;
            }

            using (library)
            {
                var devices = library.FindDevices();

                Assert.That(devices, Is.Not.Null);
            }
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }

    private static void AssertLoadSucceedsOrReportsMissingVendorRuntime(string path)
    {
        var previousDirectory = Environment.CurrentDirectory;
        try
        {
            using var library = ChuangXinUsbCanFdNativeLibrary.Load(path);
            Assert.That(library, Is.Not.Null);
        }
        catch (CanDeviceOperationException exception)
        {
            Assert.Multiple(() =>
            {
                Assert.That(exception.Error.Code, Is.EqualTo(CanDeviceErrorCode.DriverUnavailable));
                Assert.That(
                    exception.Error.AdapterErrorCode,
                    Does.Not.Contain("BADIMAGEFORMATEXCEPTION"),
                    "Native exception type names must not leak into the adapter diagnostic.");
                Assert.That(exception.Error.DiagnosticMessage, Does.Contain("official CHUANGXIN"));
            });
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }
}
