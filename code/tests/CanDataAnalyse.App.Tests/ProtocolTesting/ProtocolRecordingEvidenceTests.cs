using System.IO;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolRecordingEvidenceTests
{
    [Test]
    public async Task VerificationHonorsCancellationWithoutDiscardingTheRecordedPrefix()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m26-evidence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "evidence.asc");
            var bytes = new byte[65_539]; new Random(26).NextBytes(bytes); await File.WriteAllBytesAsync(path, bytes);
            var evidence = await ProtocolRecordingEvidence.HashAsync(new(Guid.NewGuid(), 1, true,
                new[] { new OnlineAscFileCheckpoint(path, bytes.Length) }, DateTimeOffset.UtcNow));
            await File.AppendAllTextAsync(path, "additional manual recording frames");
            using var stop = new CancellationTokenSource(); stop.Cancel();
            Exception? canceled = null;
            try { await ProtocolRecordingEvidence.VerifyAsync(evidence, stop.Token); }
            catch (Exception error) { canceled = error; }
            Assert.That(canceled, Is.InstanceOf<OperationCanceledException>());
            await ProtocolRecordingEvidence.VerifyAsync(evidence, CancellationToken.None);
            Assert.That(new FileInfo(path).Length, Is.GreaterThan(bytes.Length));
        }
        finally { Directory.Delete(directory, true); }
    }
}
