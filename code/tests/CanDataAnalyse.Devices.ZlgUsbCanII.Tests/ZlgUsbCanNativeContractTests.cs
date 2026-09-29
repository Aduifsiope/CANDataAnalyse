using System.Runtime.InteropServices;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.ZlgUsbCanII;

namespace CanDataAnalyse.Devices.ZlgUsbCanII.Tests;

public sealed class ZlgUsbCanNativeContractTests
{
    [Test]
    public void Native_layout_matches_zlgcan_1_21_headers()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Marshal.SizeOf<ZlgUsbCanDeviceInfoNative>(), Is.EqualTo(80));
            Assert.That(Marshal.SizeOf<ZlgUsbCanDeviceInfoExNative>(), Is.EqualTo(256));
            Assert.That(Marshal.SizeOf<ZlgUsbCanChannelInitConfigNative>(), Is.EqualTo(32));
            Assert.That(Marshal.SizeOf<ZlgUsbCanFrameNative>(), Is.EqualTo(16));
            Assert.That(Marshal.SizeOf<ZlgUsbCanTransmitDataNative>(), Is.EqualTo(20));
            Assert.That(Marshal.SizeOf<ZlgUsbCanReceiveDataNative>(), Is.EqualTo(24));
            Assert.That(ZlgUsbCanDeviceProfile.UsbCanII.DeviceType, Is.EqualTo(4));
            Assert.That(ZlgUsbCanDeviceProfile.UsbCanFd200U.DeviceType, Is.EqualTo(41));
            Assert.That(ZlgUsbCanDeviceProfile.UsbCanFd200U.BitrateProperty,
                Is.EqualTo("canfd_abit_baud_rate"));
        });
    }

    [Test]
    public void Bundled_x64_library_is_loadable_and_has_required_exports()
    {
        var path = ZlgUsbCanNativeLibraryLocator.GetBundledPath();

        Assert.That(File.Exists(path), Is.True, path);
        AssertLoadSucceedsOrReportsMissingVendorRuntime(path);
    }

    [Test]
    public void Bundled_sdk_enumeration_is_safe_without_assuming_hardware_presence()
    {
        var path = ZlgUsbCanNativeLibraryLocator.GetBundledPath();
        var previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = Path.GetDirectoryName(path)!;
        try
        {
            ZlgUsbCanNativeLibrary? library;
            try
            {
                library = ZlgUsbCanNativeLibrary.Load(path);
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
            using var library = ZlgUsbCanNativeLibrary.Load(path);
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
                Assert.That(exception.Error.DiagnosticMessage, Does.Contain("official ZLG"));
            });
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }
}
