using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure;

public sealed class FileSystemMetadataReader : IMetadataReader
{
    public Task<DateInferenceEvidence> ReadDateEvidenceAsync(
        ScannedFile file,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var info = new FileInfo(file.FullPath);
        var exif = IsJpeg(file.Extension)
            ? JpegExifReader.TryRead(file.FullPath)
            : null;
        return Task.FromResult(new DateInferenceEvidence(
            OriginalFileName: file.OriginalFileName,
            FileCreatedDate: info.CreationTimeUtc == DateTime.MinValue
                ? null
                : new DateTimeOffset(info.CreationTimeUtc, TimeSpan.Zero),
            FileModifiedDate: info.LastWriteTimeUtc == DateTime.MinValue
                ? null
                : new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            CameraMake: exif?.Make,
            CameraModel: exif?.Model));
    }

    private static bool IsJpeg(string extension)
    {
        return string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record JpegExifMetadata(string? Make, string? Model);

    private static class JpegExifReader
    {
        private const ushort MakeTag = 0x010F;
        private const ushort ModelTag = 0x0110;

        public static JpegExifMetadata? TryRead(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
                {
                    return null;
                }

                var offset = 2;
                while (offset + 4 <= bytes.Length)
                {
                    if (bytes[offset] != 0xFF)
                    {
                        return null;
                    }

                    while (offset < bytes.Length && bytes[offset] == 0xFF)
                    {
                        offset++;
                    }

                    if (offset >= bytes.Length)
                    {
                        return null;
                    }

                    var marker = bytes[offset++];
                    if (marker is 0xDA or 0xD9)
                    {
                        return null;
                    }

                    if (offset + 2 > bytes.Length)
                    {
                        return null;
                    }

                    var segmentLength = ReadBigEndianUInt16(bytes, offset);
                    offset += 2;
                    var payloadLength = segmentLength - 2;
                    if (payloadLength < 0 || offset + payloadLength > bytes.Length)
                    {
                        return null;
                    }

                    if (marker == 0xE1 && LooksLikeExif(bytes, offset, payloadLength))
                    {
                        return ReadExifPayload(bytes, offset + 6, payloadLength - 6);
                    }

                    offset += payloadLength;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException
                or IndexOutOfRangeException
                or OverflowException)
            {
                return null;
            }

            return null;
        }

        private static bool LooksLikeExif(byte[] bytes, int offset, int length)
        {
            return length >= 6
                && bytes[offset] == (byte)'E'
                && bytes[offset + 1] == (byte)'x'
                && bytes[offset + 2] == (byte)'i'
                && bytes[offset + 3] == (byte)'f'
                && bytes[offset + 4] == 0
                && bytes[offset + 5] == 0;
        }

        private static JpegExifMetadata? ReadExifPayload(byte[] bytes, int tiffOffset, int tiffLength)
        {
            if (tiffLength < 8 || tiffOffset + tiffLength > bytes.Length)
            {
                return null;
            }

            var littleEndian = bytes[tiffOffset] == (byte)'I' && bytes[tiffOffset + 1] == (byte)'I';
            var bigEndian = bytes[tiffOffset] == (byte)'M' && bytes[tiffOffset + 1] == (byte)'M';
            if (!littleEndian && !bigEndian)
            {
                return null;
            }

            if (ReadUInt16(bytes, tiffOffset + 2, littleEndian) != 42)
            {
                return null;
            }

            var ifdOffset = (int)ReadUInt32(bytes, tiffOffset + 4, littleEndian);
            var ifdStart = tiffOffset + ifdOffset;
            if (ifdOffset < 0 || ifdStart + 2 > tiffOffset + tiffLength)
            {
                return null;
            }

            var entryCount = ReadUInt16(bytes, ifdStart, littleEndian);
            var entryOffset = ifdStart + 2;
            string? make = null;
            string? model = null;

            for (var i = 0; i < entryCount; i++)
            {
                var entry = entryOffset + i * 12;
                if (entry + 12 > tiffOffset + tiffLength)
                {
                    break;
                }

                var tag = ReadUInt16(bytes, entry, littleEndian);
                if (tag is not MakeTag and not ModelTag)
                {
                    continue;
                }

                var type = ReadUInt16(bytes, entry + 2, littleEndian);
                var count = ReadUInt32(bytes, entry + 4, littleEndian);
                if (type != 2 || count == 0 || count > int.MaxValue)
                {
                    continue;
                }

                var value = ReadAsciiValue(bytes, tiffOffset, tiffLength, entry + 8, (int)count, littleEndian);
                if (tag == MakeTag)
                {
                    make = value;
                }
                else
                {
                    model = value;
                }
            }

            return string.IsNullOrWhiteSpace(make) && string.IsNullOrWhiteSpace(model)
                ? null
                : new JpegExifMetadata(make, model);
        }

        private static string? ReadAsciiValue(
            byte[] bytes,
            int tiffOffset,
            int tiffLength,
            int valueOffset,
            int count,
            bool littleEndian)
        {
            int start;
            if (count <= 4)
            {
                start = valueOffset;
            }
            else
            {
                var relativeOffset = (int)ReadUInt32(bytes, valueOffset, littleEndian);
                start = tiffOffset + relativeOffset;
            }

            if (start < tiffOffset || start + count > tiffOffset + tiffLength)
            {
                return null;
            }

            var text = System.Text.Encoding.ASCII.GetString(bytes, start, count).TrimEnd('\0').Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static ushort ReadBigEndianUInt16(byte[] bytes, int offset)
        {
            return (ushort)((bytes[offset] << 8) | bytes[offset + 1]);
        }

        private static ushort ReadUInt16(byte[] bytes, int offset, bool littleEndian)
        {
            return littleEndian
                ? (ushort)(bytes[offset] | (bytes[offset + 1] << 8))
                : (ushort)((bytes[offset] << 8) | bytes[offset + 1]);
        }

        private static uint ReadUInt32(byte[] bytes, int offset, bool littleEndian)
        {
            return littleEndian
                ? (uint)(bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24))
                : (uint)((bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3]);
        }
    }
}
