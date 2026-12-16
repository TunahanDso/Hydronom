using System.Text;

namespace Hydronom.Runtime.Networking;

/// <summary>UTF-8 only; never accumulates a line beyond the configured wire-byte limit.</summary>
internal sealed class BoundedNdjsonReader(Stream stream, int maxFrameBytes)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] _buffer = new byte[4096];
    private readonly byte[] _line = new byte[maxFrameBytes - 1];
    private int _offset;
    private int _available;
    private bool _first = true;

    public async ValueTask<string?> ReadLineAsync(CancellationToken token)
    {
        int length = 0;
        while (true)
        {
            if (_offset == _available)
            {
                _available = await stream.ReadAsync(_buffer.AsMemory(), token).ConfigureAwait(false);
                _offset = 0;
                if (_available == 0)
                {
                    if (length != 0) throw new InvalidDataException("Incomplete NDJSON frame at EOF.");
                    return null;
                }
            }

            int lf = Array.IndexOf(_buffer, (byte)'\n', _offset, _available - _offset);
            int end = lf >= 0 ? lf : _available;
            int count = end - _offset;
            if (count > _line.Length - length)
                throw new InvalidDataException("NDJSON frame exceeds the wire-byte limit.");

            Buffer.BlockCopy(_buffer, _offset, _line, length, count);
            length += count;
            _offset = end;
            if (lf < 0) continue;

            _offset++;
            int start = 0;
            if (_first && length >= 3 && _line[0] == 0xef && _line[1] == 0xbb && _line[2] == 0xbf)
                start = 3;
            _first = false;
            if (length > start && _line[length - 1] == '\r') length--;
            if (Array.IndexOf(_line, (byte)'\r', start, length - start) >= 0)
                throw new InvalidDataException("Unexpected CR inside NDJSON frame.");
            try { return Utf8.GetString(_line, start, length - start); }
            catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid UTF-8 frame.", ex); }
        }
    }
}
