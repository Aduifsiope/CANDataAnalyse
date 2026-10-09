using System.Text;

namespace CanDataAnalyse.Devices.Recording;

public static class OnlineAscLegacyVolumeConverter
{
    public static void Convert(string legacyPath, string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var source = Path.GetFullPath(legacyPath);
        var destination = Path.GetFullPath(outputPath);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The legacy ASC source and destination must differ.", nameof(outputPath));
        if (File.Exists(destination) || File.Exists(OnlineAscStandardCodec.MetadataPath(destination)))
            throw new IOException("The converted ASC or metadata file already exists.");

        var temporaryAsc = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var temporaryMetadata = temporaryAsc + ".meta.jsonl";
        var metadataPath = OnlineAscStandardCodec.MetadataPath(destination);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using (var sourceReader = new StreamReader(source))
            {
                var header = OnlineAscV1Codec.ReadHeader(sourceReader);
                OnlineAscV1End? end = null;
                using var frames = OnlineAscV1Codec.ReadFrames(sourceReader, header,
                    observed => end = observed).GetEnumerator();
                var hasFrame = frames.MoveNext();
                var recordedAt = hasFrame
                    ? frames.Current.HostTimestamp
                    : new DateTimeOffset(File.GetLastWriteTime(source));
                using var ascWriter = new StreamWriter(temporaryAsc, false, new UTF8Encoding(false));
                using var metadataWriter = new StreamWriter(temporaryMetadata, false, new UTF8Encoding(false));
                var timeline = new OnlineAscStandardTimeline(header.TimestampCapability);
                OnlineAscStandardCodec.WriteHeader(ascWriter, recordedAt);
                OnlineAscV1Codec.WriteHeader(metadataWriter, header);
                while (hasFrame)
                {
                    OnlineAscStandardCodec.WriteFrame(ascWriter, frames.Current, timeline);
                    OnlineAscV1Codec.WriteFrameMetadata(metadataWriter, header, frames.Current);
                    hasFrame = frames.MoveNext();
                }

                OnlineAscStandardCodec.WriteEnd(ascWriter);
                OnlineAscV1Codec.WriteEnd(metadataWriter, end!);
            }

            File.Move(temporaryAsc, destination);
            try
            {
                File.Move(temporaryMetadata, metadataPath);
            }
            catch
            {
                File.Delete(destination);
                throw;
            }
        }
        finally
        {
            File.Delete(temporaryAsc);
            File.Delete(temporaryMetadata);
        }
    }
}
