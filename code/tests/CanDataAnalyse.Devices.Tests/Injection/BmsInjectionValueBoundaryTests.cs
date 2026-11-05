using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionValueBoundaryTests
{
    private static IEnumerable<TestCaseData> FixedExamples()
    {
        yield return Example(0x0101, 3.600m, "01 01 10 0E 00 00 00 2A");
        yield return Example(0x0101, 2m, "01 01 D0 07 00 00 00 2A");
        yield return Example(0x011E, 0m, "1E 01 00 00 00 00 00 2A");
        yield return Example(0x0101, 4294967.295m, "01 01 FF FF FF FF 00 2A");
        yield return Example(0x0201, -10m, "01 02 9C FF FF FF 00 2A");
        yield return Example(0x020A, -0.1m, "0A 02 FF FF FF FF 00 2A");
        yield return Example(0x0201, -214748364.8m, "01 02 00 00 00 80 00 2A");
        yield return Example(0x0201, 214748364.7m, "01 02 FF FF FF 7F 00 2A");
        yield return Example(0x0401, 105m, "01 04 1A 04 00 00 00 2A");
        yield return Example(0x0402, 429496729.5m, "02 04 FF FF FF FF 00 2A");
        yield return Example(0x0403, 4294967295m, "03 04 FF FF FF FF 00 2A");
        yield return Example(0x0404, 50000m, "04 04 50 C3 00 00 00 2A");
        yield return Example(0x0408, 4294967295m, "08 04 FF FF FF FF 00 2A");
        yield return Example(0x0501, 10m, "01 05 10 27 00 00 00 2A");
        yield return Example(0x0501, -10m, "01 05 F0 D8 FF FF 00 2A");
        yield return Example(0x0501, -10.001m, "01 05 EF D8 FF FF 00 2A");
        yield return Example(0x0501, -2147483.648m, "01 05 00 00 00 80 00 2A");
        yield return Example(0x0501, 2147483.647m, "01 05 FF FF FF 7F 00 2A");
    }

    private static TestCaseData Example(int id, decimal value, string hex) =>
        new TestCaseData((ushort)id, value, hex).SetName($"FixedBytes_{id:X4}_{value}");

    [TestCaseSource(nameof(FixedExamples))]
    public void EncodesIndependentFixedByteExpectations(ushort id, decimal value, string expected)
    {
        var actual = BmsInjectionRequest.Set(id, value, 42);
        Assert.That(Convert.ToHexString(actual.Frame.Data.ToArray()), Is.EqualTo(expected.Replace(" ", "")));
        Assert.That(actual.Operation, Is.EqualTo(BmsInjectionOperation.Set));
    }

    [Test]
    public void DictionaryContainsExactlyThe59ProtocolIdentifiersAndTheirUnits()
    {
        var expected = Enumerable.Range(0x0101, 30).Concat(Enumerable.Range(0x0201, 10))
            .Concat(Enumerable.Range(0x0301, 10)).Concat(Enumerable.Range(0x0401, 8)).Append(0x0501).ToArray();
        Assert.That(BmsInjectionParameters.All.Select(p => (int)p.Id), Is.EqualTo(expected));
        foreach (var id in expected)
        {
            var p = BmsInjectionParameters.Get((ushort)id);
            Assert.That(p, Is.SameAs(BmsInjectionParameters.All.Single(item => item.Id == id)));
            if (id is >= 0x0101 and <= 0x011E) Assert.That((p.Unit, p.Resolution), Is.EqualTo(("V", (decimal?)0.001m)));
            if (id is >= 0x0201 and <= 0x020A) Assert.That((p.Unit, p.Resolution), Is.EqualTo(("degC", (decimal?)0.1m)));
            if (id is >= 0x0301 and <= 0x030A)
            {
                Assert.That(p.Kind, Is.EqualTo(BmsInjectionValueKind.RawBytes));
                Assert.That((p.Resolution, p.Minimum, p.Maximum), Is.EqualTo(((decimal?)null, (decimal?)null, (decimal?)null)));
                Assert.That(p.Unit, Is.Empty);
            }
            if (id is >= 0x0404 and <= 0x0408) Assert.That((p.Unit, p.Resolution), Is.EqualTo(("mAh", (decimal?)1m)));
        }
        Assert.That(BmsInjectionParameters.Get(0x0501).Kind, Is.EqualTo(BmsInjectionValueKind.SignedInteger));
        Assert.That(BmsInjectionParameters.Get(0x0501).Resolution, Is.EqualTo(0.001m));
    }

    [TestCase(0x0000), TestCase(0x0100), TestCase(0x011F), TestCase(0x0200), TestCase(0x020B)]
    [TestCase(0x0300), TestCase(0x030B), TestCase(0x0400), TestCase(0x0409), TestCase(0x0500)]
    [TestCase(0x0502), TestCase(0xFFFF)]
    public void RejectsUnknownIdentifiersInsteadOfCreatingArbitraryFrames(int id)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionParameters.Get((ushort)id));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.Set((ushort)id, 0m, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.Cancel((ushort)id, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.SetRaw((ushort)id, new byte[4], 0));
    }

    [Test]
    public void RejectsPrecisionLossIncludingDecimalDivisionRoundingAtVeryHighPrecision()
    {
        foreach (var (id, value) in new (ushort, decimal)[]
        {
            (0x0101, 3.6001m), (0x0201, -10.01m), (0x0401, 50.01m), (0x0403, 0.1m),
            (0x0404, 100.1m), (0x0501, -0.0001m), (0x0101, 1.0000000000000000000000000001m)
        })
            Assert.Throws<ArgumentException>(() => BmsInjectionRequest.Set(id, value, 0), $"{id:X4} {value}");
    }

    [Test]
    public void RejectsRepresentationalOverflowWithoutClampingOrArithmeticOverflow()
    {
        foreach (var (id, value) in new (ushort, decimal)[]
        {
            (0x0101, -0.001m), (0x0101, 4294967.296m), (0x0201, -214748364.9m),
            (0x0201, 214748364.8m), (0x0401, -0.1m), (0x0403, 4294967296m),
            (0x0501, -2147483.649m), (0x0501, 2147483.648m), (0x0101, decimal.MaxValue),
            (0x0501, decimal.MinValue)
        })
            Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.Set(id, value, 0), $"{id:X4} {value}");
    }

    [Test]
    public void RawExternalValuesPreserveEveryByteAndDoNotInferPhysicalMeaning()
    {
        var bytes = new byte[] { 0x78, 0x56, 0x34, 0x12 };
        var request = BmsInjectionRequest.SetRaw(0x0301, bytes, 255);
        bytes[0] = 0;
        Assert.That(request.Frame.Data, Is.EqualTo(new byte[] { 1, 3, 0x78, 0x56, 0x34, 0x12, 0, 255 }));
        Assert.That(request.RawValue, Is.EqualTo(0x12345678u));
        Assert.Throws<ArgumentException>(() => BmsInjectionRequest.Set(0x0301, 1m, 0));
        Assert.Throws<ArgumentException>(() => BmsInjectionRequest.SetRaw(0x0101, new byte[4], 0));
    }

    [TestCase(0), TestCase(1), TestCase(3), TestCase(5), TestCase(8)]
    public void RawExternalInputRequiresExactlyFourBytes(int length) =>
        Assert.Throws<ArgumentException>(() => BmsInjectionRequest.SetRaw(0x030A, new byte[length], 0));

    [Test]
    public void CancelUsesAnExplicitOperationForEveryParameterAndNeverASpecialValue()
    {
        foreach (var parameter in BmsInjectionParameters.All)
        {
            var request = BmsInjectionRequest.Cancel(parameter.Id, 17);
            Assert.That(request.Frame.Data, Is.EqualTo(new byte[]
                { (byte)parameter.Id, (byte)(parameter.Id >> 8), 0, 0, 0, 0, 1, 17 }));
            Assert.That(request.Operation, Is.EqualTo(BmsInjectionOperation.Cancel));
        }
        var allOnes = BmsInjectionRequest.SetRaw(0x0301, new byte[] { 255, 255, 255, 255 }, 17);
        Assert.That(allOnes.Operation, Is.EqualTo(BmsInjectionOperation.Set));
        Assert.That(allOnes.Frame.Data[6], Is.Zero);
    }

    [Test]
    public void RequestBytesAndParameterCollectionCannotBeMutatedByTheCaller()
    {
        var request = BmsInjectionRequest.Set(0x0101, 3.7m, 0);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)request.Frame.Data)[2] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<BmsInjectionParameter>)BmsInjectionParameters.All).Clear());
        Assert.That(BmsInjectionRequest.ReplyTimeout, Is.EqualTo(TimeSpan.FromSeconds(1)));
    }
}
