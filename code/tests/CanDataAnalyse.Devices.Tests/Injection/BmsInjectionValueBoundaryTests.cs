using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionValueBoundaryTests
{
    [Test]
    public void AllCellVoltagesUsesTheVersion14ExampleAndForbidsCancellation()
    {
        var request = BmsInjectionRequest.SetAllCellVoltages(3.7m, 0);
        Assert.That(Convert.ToHexString(request.Frame.Data.ToArray()), Is.EqualTo("FEFF740E00000000"));
        Assert.That(request.RawValue, Is.EqualTo(3700));
        Assert.That(request.Operation, Is.EqualTo(BmsInjectionOperation.Set));
        Assert.That(BmsInjectionParameters.All.Any(p => p.Id == 0xFFFE), Is.False);
        Assert.Throws<ArgumentException>(() => BmsInjectionRequest.Cancel(0xFFFE, 0));
        Assert.Throws<ArgumentException>(() => BmsInjectionRequest.SetRaw(0xFFFE, new byte[4], 0));
        Assert.Throws<ArgumentException>(() => BmsInjectionRequest.SetAllCellVoltages(3.7001m, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.SetAllCellVoltages(-0.001m, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.SetAllCellVoltages(4294967.296m, 0));
        Assert.That(BmsInjectionRequest.SetAllCellVoltages(4294967.295m, 255).Frame.Data,
            Is.EqualTo(new byte[] { 0xFE, 0xFF, 255, 255, 255, 255, 0, 255 }));
        Assert.That(BmsInjectionRequest.SetAllCellVoltages(0m, 42).Frame.Data,
            Is.EqualTo(new byte[] { 0xFE, 0xFF, 0, 0, 0, 0, 0, 42 }));
    }

    [Test]
    public void ClearAllUsesTheDedicatedCommandAndCannotBeSetAsAParameter()
    {
        var clear = BmsInjectionRequest.Cancel(0xFFFF, 42);
        Assert.That(Convert.ToHexString(clear.Frame.Data.ToArray()), Is.EqualTo("FFFF00000000012A"));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.Set(0xFFFF, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.SetRaw(0xFFFF, new byte[4], 0));
        Assert.That(BmsInjectionParameters.All.Any(p => p.Id == 0xFFFF), Is.False, "A command is not a settable parameter.");
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionParameters.Get(0xFFFF));
    }
    [TestCase(0u)]
    [TestCase(1u)]
    public void EveryExternalSignalEncodesOnlyABinaryLittleEndianValue(uint value)
    {
        foreach (var id in Enumerable.Range(0x0301, 10))
        {
            var request = BmsInjectionRequest.SetRaw((ushort)id, new byte[] { (byte)value, 0, 0, 0 }, 42);
            Assert.That(request.RawValue, Is.EqualTo(value));
            Assert.That(request.Frame.Data.Skip(2).Take(4), Is.EqualTo(new byte[] { (byte)value, 0, 0, 0 }));
        }
    }

    [TestCase(2u)]
    [TestCase(255u)]
    [TestCase(256u)]
    [TestCase(65536u)]
    [TestCase(0xFFFFFFFFu)]
    public void ExternalSignalsRejectAllOtherRawValuesBeforeSending(uint value)
    {
        var bytes = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        foreach (var id in Enumerable.Range(0x0301, 10))
            Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.SetRaw((ushort)id, bytes, 0));
    }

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
        yield return Example(0x020B, -12.3m, "0B 02 85 FF FF FF 00 2A");
        yield return Example(0x0210, 25.6m, "10 02 00 01 00 00 00 2A");
        yield return Example(0x0223, 214748364.7m, "23 02 FF FF FF 7F 00 2A");
        yield return Example(0x0401, 105m, "01 04 1A 04 00 00 00 2A");
        yield return Example(0x0402, 429496729.5m, "02 04 FF FF FF FF 00 2A");
        yield return Example(0x0403, 4294967295m, "03 04 FF FF FF FF 00 2A");
        yield return Example(0x0404, 50000m, "04 04 50 C3 00 00 00 2A");
        yield return Example(0x0408, 4294967295m, "08 04 FF FF FF FF 00 2A");
        yield return Example(0x0501, 10000m, "01 05 10 27 00 00 00 2A");
        yield return Example(0x0501, -10000m, "01 05 F0 D8 FF FF 00 2A");
        yield return Example(0x0501, int.MinValue, "01 05 00 00 00 80 00 2A");
        yield return Example(0x0501, int.MaxValue, "01 05 FF FF FF 7F 00 2A");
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
    public void DictionaryContainsExactlyTheVersion15ProtocolIdentifiersAndTheirUnits()
    {
        var expected = Enumerable.Range(0x0101, 30).Concat(Enumerable.Range(0x0201, 35))
            .Concat(Enumerable.Range(0x0301, 10)).Concat(Enumerable.Range(0x0401, 8)).Append(0x0501).ToArray();
        Assert.That(BmsInjectionParameters.All.Select(p => (int)p.Id), Is.EqualTo(expected));
        foreach (var id in expected)
        {
            var p = BmsInjectionParameters.Get((ushort)id);
            Assert.That(p, Is.SameAs(BmsInjectionParameters.All.Single(item => item.Id == id)));
            if (id is >= 0x0101 and <= 0x011E) Assert.That((p.Unit, p.Resolution), Is.EqualTo(("V", (decimal?)0.001m)));
            if (id is >= 0x0201 and <= 0x0223)
                Assert.That((p.Unit, p.Resolution, p.Kind), Is.EqualTo(("degC", (decimal?)0.1m, BmsInjectionValueKind.SignedInteger)));
            if (id is >= 0x0301 and <= 0x030A)
            {
                Assert.That(p.Kind, Is.EqualTo(BmsInjectionValueKind.RawBytes));
                Assert.That((p.Resolution, p.Minimum, p.Maximum), Is.EqualTo(((decimal?)null, (decimal?)null, (decimal?)null)));
                Assert.That(p.Unit, Is.Empty);
            }
            if (id is 0x0401 or 0x0402)
                Assert.That((p.Unit, p.Resolution, p.Kind), Is.EqualTo(("%", (decimal?)0.1m, BmsInjectionValueKind.UnsignedInteger)));
            if (id == 0x0403)
                Assert.That((p.Unit, p.Resolution, p.Kind), Is.EqualTo(("count", (decimal?)1m, BmsInjectionValueKind.UnsignedInteger)));
            if (id is >= 0x0404 and <= 0x0408) Assert.That((p.Unit, p.Resolution), Is.EqualTo(("mAh", (decimal?)1m)));
        }
        Assert.That(BmsInjectionParameters.Get(0x0501).Kind, Is.EqualTo(BmsInjectionValueKind.SignedInteger));
        Assert.That((BmsInjectionParameters.Get(0x0501).Unit, BmsInjectionParameters.Get(0x0501).Resolution),
            Is.EqualTo(("mA", (decimal?)1m)));
    }

    [TestCase(0x020B, BmsMosTemperatureGroup.Pmos, "PmosTemperature")]
    [TestCase(0x0210, BmsMosTemperatureGroup.MainCharge, "MainChargeMosTemperature")]
    [TestCase(0x0215, BmsMosTemperatureGroup.MainDischarge, "MainDischargeMosTemperature")]
    [TestCase(0x021A, BmsMosTemperatureGroup.ChargeBlocking, "ChargeBlockingMosTemperature")]
    [TestCase(0x021F, BmsMosTemperatureGroup.DischargeBlocking, "DischargeBlockingMosTemperature")]
    public void MosTemperatureGroupsUseFiveDistinctChannels(int firstId, BmsMosTemperatureGroup group, string key)
    {
        for (var i = 0; i < 5; i++)
        {
            var parameter = BmsInjectionParameters.Get((ushort)(firstId + i));
            Assert.That(parameter.MosTemperature, Is.EqualTo(new BmsMosTemperatureChannel(group, i + 1)));
            Assert.That(parameter.Key, Is.EqualTo(key + (i + 1)));
            Assert.That(parameter.Group, Is.EqualTo(BmsInjectionParameterGroup.Temperature));
        }
    }

    [TestCase(0x0000), TestCase(0x0100), TestCase(0x011F), TestCase(0x0200), TestCase(0x0224)]
    [TestCase(0x0300), TestCase(0x030B), TestCase(0x0400), TestCase(0x0409), TestCase(0x0500)]
    [TestCase(0x0502), TestCase(0xFFFD)]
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
            (0x0404, 100.1m), (0x0501, -0.0001m), (0x0101, 1.0000000000000000000000000001m),
            (0x021A, -12.34m)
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
            (0x0501, -2147483649m), (0x0501, 2147483648m), (0x0101, decimal.MaxValue),
            (0x0501, decimal.MinValue), (0x0219, -214748364.9m), (0x021E, 214748364.8m)
        })
            Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.Set(id, value, 0), $"{id:X4} {value}");
    }

    [Test]
    public void BinaryExternalValuesPreserveTheFourByteWireLayoutAndInputImmutability()
    {
        var bytes = new byte[] { 1, 0, 0, 0 };
        var request = BmsInjectionRequest.SetRaw(0x0301, bytes, 255);
        bytes[0] = 0;
        Assert.That(request.Frame.Data, Is.EqualTo(new byte[] { 1, 3, 1, 0, 0, 0, 0, 255 }));
        Assert.That(request.RawValue, Is.EqualTo(1u));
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
        var allOnes = BmsInjectionRequest.Set(0x0201, -0.1m, 17);
        Assert.That(allOnes.RawValue, Is.EqualTo(uint.MaxValue));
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
